using Content.Shared.Whitelist;
using Robust.Shared.GameStates;

namespace Content.Shared._Mono.ShipRepair.Components;

/// <summary>
/// Add to grid to restrict tools that can repair it.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ShipRepairRestrictComponent : Component
{
    [DataField(required: true), AutoNetworkedField]
    public EntityWhitelist ToolWhitelist = new();
}
