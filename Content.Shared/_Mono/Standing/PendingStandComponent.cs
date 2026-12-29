using Robust.Shared.GameStates;

namespace Content.Shared._White.Standing;

[RegisterComponent, NetworkedComponent]
public sealed partial class PendingStandComponent : Component
{
    public override bool SendOnlyToOwner => true;
}
