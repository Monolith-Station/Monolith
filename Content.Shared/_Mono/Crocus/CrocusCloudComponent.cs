using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Crocus;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class CrocusCloudComponent : Component
{
    [AutoNetworkedField] public int Level;
    [AutoNetworkedField] public float Cover;
    [AutoNetworkedField] public float Shadow;
    [AutoNetworkedField] public TimeSpan ChangedAt;
}
