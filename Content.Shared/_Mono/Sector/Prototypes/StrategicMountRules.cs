using Content.Shared._Crescent.Hardpoints;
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

    public (int Points, int Price) Cost(HardpointComponent mount)
    {
        var scale = mount.CompatibleTypes is weaponTypes.Hybrid or weaponTypes.Composite or weaponTypes.Synergy
            ? MixedMultiplier : 1f;
        return ((int) MathF.Ceiling(Points[mount.CompatibleSizes] * scale),
            (int) MathF.Ceiling(Prices[mount.CompatibleSizes] * scale));
    }
}
