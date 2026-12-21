using System.Linq;
using Content.Server.Administration;
using Content.Server.Audio;
using Content.Shared.Administration;
using Content.Shared.Database;
using Robust.Shared.Audio;
using Robust.Shared.ContentPack;
using Robust.Shared.Player;
using Robust.Shared.Toolshed;

namespace Content.Server._Mono.Administration.Toolshed;

[ToolshedCommand, AdminCommand(AdminFlags.Fun)]
public sealed partial class GlobalSoundCommand : AuditedToolshedCommand
{
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private ISharedPlayerManager _players = default!;

    [CommandImplementation("play")]
    public EntityUid Play(IInvocationContext ctx, [PipedArgument] EntityUid uid, string path, int volume, bool saveToReplay)
    {
        if (_players.TryGetSessionByEntity(uid, out var session))
            Play(ctx, session, path, volume, saveToReplay);
        else
            new Audit(AdminLogs, ctx, "globalsound:play request").Record(uid, false);
        return uid;
    }

    [CommandImplementation("play")]
    public ICommonSession Play(IInvocationContext ctx, [PipedArgument] ICommonSession player, string path, int volume, bool saveToReplay)
    {
        if (_players.TryGetSessionById(player.UserId, out var current) && current == player)
            Send(ctx, Filter.Empty().AddPlayer(player), path, volume, saveToReplay);
        else
            new Audit(AdminLogs, ctx, "globalsound:play request").Record(player.AttachedEntity, false);
        return player;
    }

    [CommandImplementation("play")]
    public IEnumerable<EntityUid> Play(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets,
        string path, int volume, bool saveToReplay)
    {
        var entities = targets.ToArray();
        var filter = Filter.Empty();
        foreach (var uid in entities)
        {
            if (_players.TryGetSessionByEntity(uid, out var player))
                filter.AddPlayer(player);
        }
        Send(ctx, filter, path, volume, saveToReplay);
        return entities;
    }

    [CommandImplementation("play")]
    public IEnumerable<ICommonSession> Play(IInvocationContext ctx, [PipedArgument] IEnumerable<ICommonSession> targets,
        string path, int volume, bool saveToReplay)
    {
        var sessions = targets.ToArray();
        var filter = Filter.Empty();
        foreach (var player in sessions)
        {
            if (_players.TryGetSessionById(player.UserId, out var current) && current == player)
                filter.AddPlayer(player);
        }
        Send(ctx, filter, path, volume, saveToReplay);
        return sessions;
    }

    private void Send(IInvocationContext ctx, Filter recipients, string path, int volume, bool saveToReplay)
    {
        var valid = volume is >= -80 and <= 0 && ToolshedInput.ValidSound(_resources, path);
        if (valid && recipients.Count != 0)
            GetSys<ServerGlobalSoundSystem>().PlayAdminGlobal(recipients, new ResolvedPathSpecifier(path),
                AudioParams.Default.WithVolume(volume).AddVolume(-8), saveToReplay);

        var outcome = !valid ? "rejected" : recipients.Count == 0 ? "no recipients" : "sent";
        var actor = (object?) ctx.Session ?? ctx.User?.ToString() ?? "server console";
        var players = string.Join(", ", recipients.Recipients.Take(8).Select(player => player.Name));
        AdminLogs.Add(LogType.AdminCommands,
            $"{actor:actor} globalsound:play {(valid ? path : "<invalid>")} {volume}dB replay={saveToReplay}: {outcome}, {recipients.Count} recipients ({players})");
        if (!valid)
            ctx.ReportInputError("mono-toolshed-bad-sound");
    }
}
