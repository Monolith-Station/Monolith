using System.Linq;
using Content.Server._Mono.Research.PointDiskPrinter.Components;
using Content.Server.Power.Components;
using Content.Server.Research.Disk;
using Content.Server.Research.Systems;
using Content.Shared._Mono.Research;
using Content.Shared.Cargo.Components;
using Content.Shared.Research.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class PointDiskPrinterTest
{
    private static EntProtoId Printer = "ComputerTechnologyDiskTerminal";
    private static EntProtoId ResearchServer = "ResearchAndDevelopmentServer";

    [Test]
    public async Task ValidatesAmountAndPrintsExactDisk()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var research = server.System<ResearchSystem>();
        const int max = 150_000;

        await server.WaitAssertion(() =>
        {
            var printer = entities.SpawnAttachedTo(Printer, map.GridCoords);
            Assert.That(entities.GetComponent<PointDiskConsoleComponent>(printer).MaxPoints, Is.EqualTo(max));
            entities.RemoveComponent<ApcPowerReceiverComponent>(printer);
            var researchServer = entities.SpawnAttachedTo(ResearchServer, map.GridCoords);
            var balance = entities.GetComponent<ResearchServerComponent>(researchServer);
            research.RegisterClient(printer, researchServer);
            research.ModifyServerPoints(researchServer, max - 1 - balance.Points);

            foreach (var invalid in new[] { -1, 0, max, max + 1 })
                entities.EventBus.RaiseLocalEvent(printer, new PointDiskConsolePrintDiskMessage(invalid));

            Assert.That(entities.HasComponent<PointDiskConsolePrintingComponent>(printer), Is.False);
            Assert.That(balance.Points, Is.EqualTo(max - 1));

            research.ModifyServerPoints(researchServer, 10);
            entities.EventBus.RaiseLocalEvent(printer, new PointDiskConsolePrintDiskMessage(max + 1));
            Assert.That(entities.HasComponent<PointDiskConsolePrintingComponent>(printer), Is.False);
            entities.EventBus.RaiseLocalEvent(printer, new PointDiskConsolePrintDiskMessage(max));
            entities.EventBus.RaiseLocalEvent(printer, new PointDiskConsolePrintDiskMessage(1));
            Assert.That(balance.Points, Is.EqualTo(9));
        });

        await pair.RunSeconds(1.5f);
        await server.WaitAssertion(() =>
        {
            var disk = entities.AllComponents<ResearchDiskComponent>().Single();
            Assert.That(disk.Component.Points, Is.EqualTo(max));
            Assert.That(entities.GetComponent<StaticPriceComponent>(disk.Uid).Price, Is.EqualTo(30_000));
        });

        await pair.CleanReturnAsync();
    }
}
