using Content.Shared.Shuttles.BUIStates;
using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Shuttles.Components;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class GridDocksComponent : Component
{
    [AutoNetworkedField]
    public List<DockingPortState> Ports = new();
}
