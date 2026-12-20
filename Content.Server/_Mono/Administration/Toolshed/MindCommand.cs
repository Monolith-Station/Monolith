using System.Linq;
using Content.Server._Mono.Administration.Toolshed;
using Content.Server.Administration.Managers;
using Content.Shared.Administration;
using Content.Shared.Database;
using Content.Shared.Ghost;
using Content.Shared.Mind;
using Robust.Shared.Player;
using Robust.Shared.Toolshed;
using Robust.Shared.Toolshed.Errors;

namespace Content.Server.Mind.Toolshed;

public sealed partial class MindCommand
{
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private ISharedPlayerManager _players = default!;

    private record struct MindTarget(ICommonSession? Player, Guid? User, EntityUid? Mind, EntityUid? Body, EntityUid? Visiting);

    private MindTarget Capture(ICommonSession player)
    {
        _mind ??= GetSys<SharedMindSystem>();
        if (_mind.TryGetMind(player, out var id, out var mind))
            return Capture(id, mind, player);
        return new MindTarget(player, player.UserId.UserId, null, player.AttachedEntity, null);
    }

    private MindTarget Capture(EntityUid id, MindComponent mind, ICommonSession? player = null)
    {
        if (player == null)
            _players.TryGetSessionById(mind.UserId, out player);
        return new MindTarget(player, mind.UserId?.UserId, id, mind.OwnedEntity, mind.VisitingEntity);
    }

    private void LogMind(Audit audit, MindTarget before, EntityUid? target, bool success, string outcome, EntityUid? result = null)
    {
        if (!audit.IncludeDetail(success))
            return;

        var user = before.User?.ToString() ?? "no user";
        AdminLogs.Add(LogType.Mind, LogImpact.High,
            $"{audit.Actor:actor} {audit.Command:command} for {before.Player:player} ({user:userId}), mind {before.Mind:mind}, body {before.Body:body}, visiting {before.Visiting:visiting}, target {target}: {outcome:outcome}, resulting mind {result}");
    }

    [CommandImplementation("takeover")]
    public EntityUid Takeover(IInvocationContext ctx, [PipedArgument] EntityUid target)
        => TakeControl(ctx, target, ctx.Session, "mind:takeover", false);

    [CommandImplementation("takeoverwipe")]
    public EntityUid TakeoverWipe(IInvocationContext ctx, [PipedArgument] EntityUid target)
        => TakeControl(ctx, target, ctx.Session, "mind:takeoverwipe", true);

    [CommandImplementation("controlwipe")]
    public EntityUid ControlWipe(IInvocationContext ctx, [PipedArgument] EntityUid target, ICommonSession player)
        => TakeControl(ctx, target, player, "mind:controlwipe", true);

    private bool CanControl(ICommonSession player, EntityUid target)
    {
        _mind ??= GetSys<SharedMindSystem>();
        return TryComp<MetaDataComponent>(target, out var meta) && meta.EntityLifeStage < EntityLifeStage.Terminating &&
            !EntityManager.IsQueuedForDeletion(target) &&
            _players.TryGetSessionById(player.UserId, out var current) && current == player &&
            (!_players.TryGetSessionByEntity(target, out var occupant) || occupant == player) &&
            (!_mind.TryGetMind(target, out _, out var mind) || mind.UserId == player.UserId);
    }

    private EntityUid TakeControl(IInvocationContext ctx, EntityUid target, ICommonSession? player, string command, bool wipe)
    {
        using var audit = new Audit(AdminLogs, ctx, command, LogType.Mind, LogImpact.High);
        if (player == null)
        {
            LogMind(audit, default, target, false, "rejected: no session");
            ctx.ReportError(new NotForServerConsoleError());
            return target;
        }

        var before = Capture(player);
        if (!Allowed(ctx, AdminFlags.Fun) || wipe && !Allowed(ctx, AdminFlags.Admin))
        {
            LogMind(audit, before, target, false, "denied");
            return target;
        }

        var transient = wipe && HasComp<GhostComponent>(target) &&
            (player.AttachedEntity == target || before.Body == target || before.Visiting == target);
        if (transient || !CanControl(player, target))
        {
            LogMind(audit, before, target, false, transient ? "rejected: transient observer" : "rejected: unavailable target or session");
            ctx.ReportInputError("mono-toolshed-control-failed");
            return target;
        }

        _mind ??= GetSys<SharedMindSystem>();
        var success = false;
        var outcome = "control interrupted";
        try
        {
            if (wipe && before.Mind != null)
            {
                outcome = "wipe interrupted";
                _mind.WipeMind(player);
                outcome = "control aborted after wipe";
                if (_mind.TryGetMind(player, out _, out _) || !CanControl(player, target))
                {
                    ctx.ReportInputError("mono-toolshed-control-failed");
                    return target;
                }
            }

            _mind.ControlMob(player.UserId, target);
            success = _mind.TryGetMind(player, out _, out var mind) && mind.CurrentEntity == target &&
                player.AttachedEntity == target && !EntityManager.IsQueuedForDeletion(target);
            outcome = success ? "control succeeded" : "control failed";
            if (!success)
                ctx.ReportInputError("mono-toolshed-control-failed");
        }
        finally
        {
            LogMind(audit, before, target, success, outcome, _mind.GetMind(player.UserId));
        }
        return target;
    }

    [CommandImplementation("wipe")]
    public EntityUid Wipe(IInvocationContext ctx, [PipedArgument] EntityUid target)
    {
        using var audit = new Audit(AdminLogs, ctx, "mind:wipe", LogType.Mind, LogImpact.High);
        Wipe(ctx, audit, target, null);
        return target;
    }

    [CommandImplementation("wipe")]
    public ICommonSession Wipe(IInvocationContext ctx, [PipedArgument] ICommonSession player)
    {
        using var audit = new Audit(AdminLogs, ctx, "mind:wipe", LogType.Mind, LogImpact.High);
        Wipe(ctx, audit, null, player);
        return player;
    }

    [CommandImplementation("wipe")]
    public IEnumerable<EntityUid> Wipe(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets)
    {
        using var audit = new Audit(AdminLogs, ctx, "mind:wipe", LogType.Mind, LogImpact.High);
        var entities = targets.ToArray();
        foreach (var uid in entities)
            Wipe(ctx, audit, uid, null);
        return entities;
    }

    [CommandImplementation("wipe")]
    public IEnumerable<ICommonSession> Wipe(IInvocationContext ctx, [PipedArgument] IEnumerable<ICommonSession> players)
    {
        using var audit = new Audit(AdminLogs, ctx, "mind:wipe", LogType.Mind, LogImpact.High);
        var sessions = players.ToArray();
        foreach (var player in sessions)
            Wipe(ctx, audit, null, player);
        return sessions;
    }

    private void Wipe(IInvocationContext ctx, Audit audit, EntityUid? target, ICommonSession? player)
    {
        if (!Allowed(ctx, AdminFlags.Admin))
        {
            LogMind(audit, player == null ? default : Capture(player), target, false, "denied");
            return;
        }

        _mind ??= GetSys<SharedMindSystem>();
        if (target is { } uid ? !_mind.TryGetMind(uid, out var id, out var mind) :
            player == null || !_players.TryGetSessionById(player.UserId, out var current) || current != player ||
            !_mind.TryGetMind(player, out id, out mind))
        {
            LogMind(audit, player == null ? default : Capture(player), target, false, "rejected: no current mind");
            ctx.ReportInputError("mono-toolshed-no-mind");
            return;
        }

        var before = Capture(id, mind, player);
        var success = false;
        try
        {
            _mind.WipeMind(id, mind);
            success = mind.UserId == null && mind.OwnedEntity == null;
        }
        finally
        {
            LogMind(audit, before, target ?? before.Body, success, success ? "wipe succeeded" : "wipe failed");
        }
        if (!success)
            ctx.ReportInputError("mono-toolshed-control-failed");
    }

    private bool Allowed(IInvocationContext ctx, AdminFlags flag)
    {
        if (ctx.Session is { } session ? _admins.HasAdminFlag(session, flag) : ctx.User == null)
            return true;

        ctx.ReportInputError("mono-toolshed-mind-denied");
        return false;
    }
}
