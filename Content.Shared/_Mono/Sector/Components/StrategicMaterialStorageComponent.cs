using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Mono.Sector.Components;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class StrategicMaterialStorageComponent : Component
{
    [DataField, AutoNetworkedField]
    public Dictionary<string, int> Materials = new();

    [DataField, AutoNetworkedField]
    public int MaxUnits = 2000;

    [DataField, AutoNetworkedField]
    public int UpkeepBaseCash = 20000;

    [DataField, AutoNetworkedField]
    public float UpkeepLinearPerUnit = 40f;

    [DataField, AutoNetworkedField]
    public float UpkeepQuadraticPerUnit = 0.18f;

    [DataField, AutoNetworkedField]
    public int UpkeepCashCap = 200000;

    [DataField, AutoNetworkedField]
    public float UpkeepIntervalSeconds = 1800f;

    // The IRS steals this much from each of your material stacks when you fail to pay
    [DataField, AutoNetworkedField]
    public float UnpaidSeizeFraction = 0.05f;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan NextUpkeep;

    [DataField, AutoNetworkedField]
    public HashSet<string> AllowedMaterials = [];
}
