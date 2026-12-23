using Content.Shared._NF.Standing;
using Content.Shared.Standing;
using Robust.Shared.Timing;

namespace Content.Shared.Hands.EntitySystems;

public abstract partial class SharedHandsSystem
{
    [Dependency] private IGameTiming _fallTiming = default!;

    public void DropHandItems(EntityUid uid)
    {
        if (_fallTiming.ApplyingState || TerminatingOrDeleted(uid) || HasComp<PreventDropOnDownedComponent>(uid))
            return;

        var ev = new DropHandItemsEvent();
        RaiseLocalEvent(uid, ref ev, false);
    }
}
