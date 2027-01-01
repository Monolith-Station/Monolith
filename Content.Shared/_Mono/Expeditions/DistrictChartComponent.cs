using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Expeditions;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DistrictChartComponent : Component
{
    [AutoNetworkedField]
    public DistrictChart Chart = default!;
}
