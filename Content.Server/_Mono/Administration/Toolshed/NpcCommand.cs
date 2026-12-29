using Content.Server.Administration;
using Content.Server.NPC.HTN;
using Content.Shared.Administration;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Toolshed;

namespace Content.Server._Mono.Administration.Toolshed;

[ToolshedCommand, AdminCommand(AdminFlags.Fun)]
public sealed class NpcCommand : AuditedToolshedCommand
{
    private bool AssignTask(IInvocationContext ctx, EntityUid uid, ProtoId<HTNCompoundPrototype> task)
    {
        if (Deleted(uid) || HasComp<ActorComponent>(uid))
        {
            ctx.ReportInputError("mono-toolshed-npc-target");
            return false;
        }

        var htn = EnsureComp<HTNComponent>(uid);
        if (htn.RootTask?.Task == task)
            return true;

        var restart = htn.Enabled && htn.RootTask != null;
        if (restart)
            Stop(uid, htn);
        htn.RootTask = new HTNCompoundTask { Task = task };
        if (restart)
            GetSys<HTNSystem>().SetHTNEnabled((uid, htn), true);
        return true;
    }

    private bool Toggle(IInvocationContext ctx, EntityUid uid, bool enabled)
    {
        if (!TryComp<HTNComponent>(uid, out var htn) || htn.RootTask == null || enabled && HasComp<ActorComponent>(uid))
        {
            ctx.ReportInputError("mono-toolshed-npc-task");
            return false;
        }
        if (enabled)
            GetSys<HTNSystem>().SetHTNEnabled((uid, htn), true);
        else if (htn.Enabled)
            Stop(uid, htn);
        return htn.Enabled == enabled;
    }

    private void Stop(EntityUid uid, HTNComponent htn)
    {
        GetSys<HTNSystem>().SetHTNEnabled((uid, htn), false);
        htn.PlanningJob = null;
    }

    [CommandImplementation("sethtn")]
    public EntityUid SetTask(IInvocationContext ctx, [PipedArgument] EntityUid uid, ProtoId<HTNCompoundPrototype> task)
        => Run(ctx, $"npc:sethtn {task}", uid, target => AssignTask(ctx, target, task));

    [CommandImplementation("setenabled")]
    public EntityUid SetEnabled(IInvocationContext ctx, [PipedArgument] EntityUid uid, bool enabled)
        => Run(ctx, $"npc:setenabled {enabled}", uid, target => Toggle(ctx, target, enabled));

    [CommandImplementation("sethtn")]
    public IEnumerable<EntityUid> SetTask(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, ProtoId<HTNCompoundPrototype> task)
        => Run(ctx, $"npc:sethtn {task}", targets, uid => AssignTask(ctx, uid, task));

    [CommandImplementation("setenabled")]
    public IEnumerable<EntityUid> SetEnabled(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, bool enabled)
        => Run(ctx, $"npc:setenabled {enabled}", targets, uid => Toggle(ctx, uid, enabled));
}
