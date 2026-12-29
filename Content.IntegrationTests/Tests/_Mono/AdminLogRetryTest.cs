using System.Collections.Generic;
using System.IO;
using System.Linq;
using Content.Server.Administration.Logs;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Shared.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Robust.Shared.Configuration;
using Robust.Shared.IoC;
using Robust.Shared.Log;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class AdminLogRetryTest
{
    [Test]
    public async Task LostAcknowledgementAcrossRounds()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true, AdminLogsEnabled = true });
        var server = pair.Server;
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<SqliteServerDbContext>().UseSqlite(connection).Options;
        var db = new ServerDbSqlite(() => options, true, server.ResolveDependency<IConfigurationManager>(), true,
            server.ResolveDependency<ILogManager>().GetSawmill("db.ops"));
        var (station, _) = await db.AddOrGetServer("local");
        var first = await db.AddNewRound(station);
        var second = await db.AddNewRound(station);
        var writes = new List<(int Round, int Id)[]>();
        var proxy = new Mock<IServerDbManager>();
        proxy.Setup(m => m.AddAdminLogs(It.IsAny<List<AdminLog>>())).Returns(async (List<AdminLog> logs) =>
        {
            writes.Add(logs.Select(log => (log.RoundId, log.Id)).ToArray());
            await db.AddAdminLogs(logs);
            if (writes.Count == 1)
                throw new IOException("Lost the acknowledgement after commit.");
        });

        var manager = new AdminLogManager();
        await server.WaitPost(() =>
        {
            var dependencies = IDependencyCollection.CreateFrom(IoCManager.Resolve<IDependencyCollection>());
            dependencies.RegisterInstance<IServerDbManager>(proxy.Object);
            dependencies.RegisterInstance<AdminLogManager>(manager);
            dependencies.BuildGraph();
            manager.Initialize();
            manager.Add(LogType.Unknown, $"Lobby");
            manager.RoundStarting(first);
            manager.RunLevelChanged(GameRunLevel.InRound);
            manager.Update();
            manager.Add(LogType.Unknown, $"Late");
            manager.RunLevelChanged(GameRunLevel.PreRoundLobby);
            manager.RoundStarting(second);
            manager.RunLevelChanged(GameRunLevel.InRound);
            manager.Add(LogType.Unknown, $"Next round");
        });
        await manager.Shutdown();

        Assert.That(writes, Has.Count.EqualTo(2));
        Assert.That(writes[0], Is.EqualTo(new[] { (first, 1) }));
        Assert.That(writes[1], Is.EqualTo(new[] { (first, 1), (first, 2), (second, 1) }));
        Assert.That(await db.CountAdminLogs(first), Is.EqualTo(2));
        Assert.That(await db.CountAdminLogs(second), Is.EqualTo(1));
        Assert.That(await manager.CurrentRoundLogs(), Has.Count.EqualTo(1));
        await pair.CleanReturnAsync();
    }
}
