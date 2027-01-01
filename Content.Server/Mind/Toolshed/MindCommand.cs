using Content.Shared.Mind;
// Mono Start
using Content.Server._Mono.Administration.Toolshed;
using Content.Shared.Database;
// Mono End
using Robust.Shared.Player;
using Robust.Shared.Toolshed;
using Robust.Shared.Toolshed.Errors;
using Robust.Shared.Toolshed.Syntax;

namespace Content.Server.Mind.Toolshed;

/// <summary>
///     Mono - Contains various mind-manipulation commands like getting minds, controlling mobs, etc.
/// </summary>
[ToolshedCommand]
public sealed partial class MindCommand : AuditedToolshedCommand
{
    private SharedMindSystem? _mind;

    [CommandImplementation("get")]
    public MindComponent? Get([PipedArgument] ICommonSession session)
    {
        _mind ??= GetSys<SharedMindSystem>();
        return _mind.TryGetMind(session, out _, out var mind) ? mind : null;
    }

    [CommandImplementation("get")]
    public MindComponent? Get([PipedArgument] EntityUid ent)
    {
        _mind ??= GetSys<SharedMindSystem>();
        return _mind.TryGetMind(ent, out _, out var mind) ? mind : null;
    }

    [CommandImplementation("control")]
    public EntityUid Control(IInvocationContext ctx, [PipedArgument] EntityUid target, ICommonSession player)
    {
        _mind ??= GetSys<SharedMindSystem>();
        using var audit = new Audit(AdminLogs, ctx, "mind:control", LogType.Mind, LogImpact.High);
        if (!_mind.TryGetMind(player, out var mindId, out var mind))
        {
            LogMind(audit, Capture(player), target, false, "rejected: no current mind");
            ctx.ReportError(new SessionHasNoEntityError(player));
            return target;
        }

        var before = Capture(mindId, mind, player);
        var success = false;
        try
        {
            _mind.TransferTo(mindId, target, ghostCheckOverride: true, mind: mind); // Monolith: Bugfix
            success = mind.OwnedEntity == target;
        }
        finally
        {
            LogMind(audit, before, target, success, success ? "transfer succeeded" : "transfer failed", mindId);
        }
        return target;
    }
}
