using System.Linq;
using Content.Server.Administration;
using Content.Shared._Mono.Administration.Toolshed;
using Content.Shared.Administration;
using Content.Shared.Inventory;
using Robust.Shared.Player;
using Robust.Shared.Toolshed;

namespace Content.Server._Mono.Administration.Toolshed;

[ToolshedCommand, AdminCommand(AdminFlags.VarEdit)]
public sealed partial class FixInputCommand : AuditedToolshedCommand
{
    [Dependency] private IEntityNetworkManager _network = default!;
    [Dependency] private ISharedPlayerManager _players = default!;

    [CommandImplementation]
    public void Refresh(IInvocationContext ctx)
    {
        if (ExecutingEntity(ctx) is { } uid)
            Refresh(ctx, uid);
        else
            new Audit(AdminLogs, ctx, "fixinput request").Record(null, false);
    }

    private bool Send(IInvocationContext ctx, EntityUid uid)
    {
        if (!_players.TryGetSessionByEntity(uid, out var player) || player.AttachedEntity != uid)
        {
            ctx.ReportInputError("mono-toolshed-no-player");
            return false;
        }
        _network.SendSystemNetworkMessage(new RefreshInputEvent(EntityManager.GetNetEntity(uid)), player.Channel);
        return true;
    }

    [CommandImplementation]
    public EntityUid Refresh(IInvocationContext ctx, [PipedArgument] EntityUid uid)
        => Run(ctx, "fixinput request", uid, target => Send(ctx, target));

    [CommandImplementation]
    public IEnumerable<EntityUid> Refresh(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets)
        => Run(ctx, "fixinput request", targets.Distinct(), uid => Send(ctx, uid));
}

[ToolshedCommand(Name = "ccomp"), AdminCommand(AdminFlags.VarEdit)]
public sealed class ClientCompCommand : AuditedToolshedCommand
{
    public enum ClientFeature : byte
    {
        InventorySlots,
    }

    private bool Set(IInvocationContext ctx, EntityUid uid, ClientFeature feature, bool enable)
    {
        if (feature != ClientFeature.InventorySlots || Deleted(uid) || enable && !HasComp<InventoryComponent>(uid))
        {
            ctx.ReportInputError("mono-toolshed-no-inventory");
            return false;
        }
        if (enable)
            EnsureComp<ToolshedInventorySlotsComponent>(uid);
        else
            RemComp<ToolshedInventorySlotsComponent>(uid);
        return true;
    }

    [CommandImplementation("ensure")]
    public EntityUid Ensure(IInvocationContext ctx, [PipedArgument] EntityUid uid, ClientFeature feature)
        => Run(ctx, $"ccomp:ensure {feature}", uid, target => Set(ctx, target, feature, true));

    [CommandImplementation("rm")]
    public EntityUid Remove(IInvocationContext ctx, [PipedArgument] EntityUid uid, ClientFeature feature)
        => Run(ctx, $"ccomp:rm {feature}", uid, target => Set(ctx, target, feature, false));

    [CommandImplementation("ensure")]
    public IEnumerable<EntityUid> Ensure(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, ClientFeature feature)
        => Run(ctx, $"ccomp:ensure {feature}", targets, uid => Set(ctx, uid, feature, true));

    [CommandImplementation("rm")]
    public IEnumerable<EntityUid> Remove(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, ClientFeature feature)
        => Run(ctx, $"ccomp:rm {feature}", targets, uid => Set(ctx, uid, feature, false));
}
