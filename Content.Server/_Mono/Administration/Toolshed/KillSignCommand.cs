using Content.Server.Administration;
using Content.Server.Administration.Components;
using Content.Shared.Administration;
using Content.Shared.Administration.Components;
using Robust.Shared.GameStates;
using Robust.Shared.Toolshed;

namespace Content.Server._Mono.Administration.Toolshed;

public sealed partial class KillSignSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<KillSignComponent, ComponentGetState>(OnGetState);
    }

    public void Set(EntityUid uid, KillSignType sign)
    {
        var component = EnsureComp<KillSignComponent>(uid);
        if (component.Sign == sign)
            return;

        component.Sign = sign;
        Dirty(uid, component);
    }

    private void OnGetState(Entity<KillSignComponent> ent, ref ComponentGetState args)
        => args.State = new KillSignState(ent.Comp.Sign);
}

[ToolshedCommand, AdminCommand(AdminFlags.Fun)]
public sealed class KillSignCommand : AuditedToolshedCommand
{
    [CommandImplementation("list")]
    public void List(IInvocationContext ctx)
    {
        ctx.WriteLine(string.Join(", ", Enum.GetNames<KillSignType>()));
        using var audit = new Audit(AdminLogs, ctx, "killsign:list");
        audit.Record(ctx.Session?.AttachedEntity, true);
    }

    private bool SetSign(IInvocationContext ctx, EntityUid uid, KillSignType sign)
    {
        if (Deleted(uid) || !Enum.IsDefined(sign))
        {
            ctx.ReportInputError("mono-toolshed-bad-sign");
            return false;
        }

        GetSys<KillSignSystem>().Set(uid, sign);
        return true;
    }

    [CommandImplementation("set")]
    public EntityUid Set(IInvocationContext ctx, [PipedArgument] EntityUid uid, KillSignType sign)
        => Run(ctx, $"killsign:set {sign}", uid, target => SetSign(ctx, target, sign));

    [CommandImplementation("rm")]
    public EntityUid Remove(IInvocationContext ctx, [PipedArgument] EntityUid uid)
        => Run(ctx, "killsign:rm", uid, target => EntityManager.RemoveComponent<KillSignComponent>(target));

    [CommandImplementation("set")]
    public IEnumerable<EntityUid> Set(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, KillSignType sign)
        => Run(ctx, $"killsign:set {sign}", targets, uid => SetSign(ctx, uid, sign));

    [CommandImplementation("rm")]
    public IEnumerable<EntityUid> Remove(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets)
        => Run(ctx, "killsign:rm", targets, uid => EntityManager.RemoveComponent<KillSignComponent>(uid));
}
