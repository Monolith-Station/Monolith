using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.Company;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector.Prototypes;

[DataDefinition]
public sealed partial class StrategicMountRules
{
    [DataField(required: true)] public int Spacing;
    [DataField(required: true)] public float Pressure;
    [DataField(required: true)] public int HourlyUpkeep;
    [DataField(required: true)] public float MixedMultiplier;
    [DataField(required: true)] public Dictionary<weaponSizes, int> Points = new();
    [DataField(required: true)] public Dictionary<weaponSizes, int> Prices = new();
    [DataField(required: true)] public List<EntProtoId<HardpointComponent>> Mounts = new();
    [DataField(required: true)] public ComponentRegistry Movable = new();
    [DataField(required: true)] public List<StrategicMachineRule> Machines = new();
    [DataField] public Dictionary<EntProtoId, EntProtoId> Tabletops = new();
    [DataField(required: true)] public Dictionary<string, StrategicUpgradeRule> Upgrades = new();

    public (int Points, int Price) Cost(HardpointComponent mount)
    {
        var scale = mount.CompatibleTypes is weaponTypes.Hybrid or weaponTypes.Composite or weaponTypes.Synergy
            ? MixedMultiplier : 1f;
        return ((int) MathF.Ceiling(Points[mount.CompatibleSizes] * scale),
            (int) MathF.Ceiling(Prices[mount.CompatibleSizes] * scale));
    }
}

[DataDefinition]
public sealed partial class StrategicMachineRule
{
    [DataField(required: true)] public EntProtoId Prototype;
    [DataField(required: true)] public LocId Category;
    [DataField(required: true)] public int Price;
    [DataField(required: true)] public int Seconds;
    [DataField] public Vector2i Size = Vector2i.One;
    [DataField] public bool Rotatable = true;
    [DataField] public bool MenuOnly;
    [DataField] public Dictionary<ProtoId<CompanyPrototype>, EntProtoId>? CompanyModels;

    public EntProtoId Model(ProtoId<CompanyPrototype>? owner) =>
        owner is { } company && CompanyModels != null && CompanyModels.TryGetValue(company, out var model) ? model : Prototype;
}

[DataDefinition]
public sealed partial class StrategicUpgradeRule
{
    [DataField(required: true)] public int Step;
    [DataField(required: true)] public int Price;
    [DataField(required: true)] public int Points;
    [DataField(required: true)] public int Seconds;
}
