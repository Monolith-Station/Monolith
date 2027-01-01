using Content.Shared._Mono.ShipRepair;
using Content.Shared.DoAfter;
using Content.Shared.SprayPainter;
using Content.Shared.Tools.Systems;
using Content.Shared.Xenoarchaeology.Artifact.XAT.Components;
using Robust.Shared.Player;

namespace Content.Server.DoAfter;

public sealed partial class DoAfterSystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ActiveDoAfterComponent, PlayerDetachedEvent>(OnPlayerDetached);
    }

    private void OnPlayerDetached(Entity<ActiveDoAfterComponent> ent, ref PlayerDetachedEvent args)
    {
        if (!TryComp<DoAfterComponent>(ent, out var actions))
            return;

        foreach (var (id, action) in actions.DoAfters)
        {
            if (action.Cancelled || action.Completed)
                continue;

            if (action.Args.Event is ShipRepairDoAfterEvent or SprayPaintObjectDoAfterEvent
                or SprayPainterDoorDoAfterEvent or SprayPainterPipeDoAfterEvent
                or SharedToolSystem.ToolDoAfterEvent { WrappedEvent: XATToolUseDoAfterEvent })
                Cancel(ent, id, actions);
        }
    }
}
