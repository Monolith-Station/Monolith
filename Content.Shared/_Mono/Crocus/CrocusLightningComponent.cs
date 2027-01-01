using System.Numerics;
using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Crocus;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class CrocusLightningComponent : Component
{
    [AutoNetworkedField] public TimeSpan Strike;
    [AutoNetworkedField] public Vector2 Position;
    [AutoNetworkedField] public int Level;
    [AutoNetworkedField] public TimeSpan Duration;
    [AutoNetworkedField] public Color Flash;
}
