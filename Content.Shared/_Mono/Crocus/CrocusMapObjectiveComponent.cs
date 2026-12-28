using System.Numerics;
using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Crocus;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, UnsavedComponent]
public sealed partial class CrocusMapObjectiveComponent : Component
{
    [AutoNetworkedField] public string Site = string.Empty;
    [AutoNetworkedField] public Vector2 Position;
    [AutoNetworkedField] public int Level;
}
