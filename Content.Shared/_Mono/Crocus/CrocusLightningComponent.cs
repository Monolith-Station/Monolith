using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Crocus;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class CrocusLightningComponent : Component
{
    [AutoNetworkedField] public TimeSpan Strike;
    [AutoNetworkedField] public TimeSpan Duration;
    [AutoNetworkedField] public Color Flash;
}
