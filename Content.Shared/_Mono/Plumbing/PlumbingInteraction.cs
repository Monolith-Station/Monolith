using Content.Shared._Mono.Plumbing;
using Content.Shared.Atmos;
using Content.Shared.Hands.Components;
using Content.Shared.SubFloor;

namespace Content.Shared.Interaction
{
    public abstract partial class SharedInteractionSystem
    {
        private bool IsCoveredPlumbingDuct(EntityUid? target)
        {
            return TryComp<SubFloorHideComponent>(target, out var floor) && floor.BlockInteractions && floor.IsUnderCover &&
                TryComp<PlumbingConnectorComponent>(target, out var connector) && connector.Deployable && connector.Duct != PipeDirection.None;
        }
    }
}

namespace Content.Shared.SubFloor
{
    public abstract partial class SharedSubFloorHideSystem
    {
        private bool IsPlumbingToolUse(EntityUid target, EntityUid user, EntityUid? used)
        {
            return used != null && HasComp<RpldComponent>(used) && TryComp<HandsComponent>(user, out var hands) &&
                hands.ActiveHandEntity == used && TryComp<PlumbingConnectorComponent>(target, out var connector) &&
                connector.Deployable && connector.Duct != PipeDirection.None;
        }
    }
}
