using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Expeditions;

[Flags]
public enum DistrictRisk : byte
{
    Reinforced = 1,
    Blackout = 2,
    HotCargo = 4,
    Counterattack = 8,
    DeadMansSwitch = 16,
    Contaminated = 32,
    Fortified = 64,
    EliteDetail = 128,
}

[DataDefinition]
public sealed partial class DistrictRisks
{
    [DataField(required: true)]
    public List<int> Counts = new();

    [DataField(required: true)]
    public Dictionary<DistrictRisk, int> Bonuses = new();

    [DataField(required: true)]
    public EntProtoId Guards;

    [DataField(required: true)]
    public EntProtoId Elite;

    [DataField(required: true)]
    public EntProtoId Reserves;

    [DataField(required: true)]
    public float ReserveDistance;

    [DataField(required: true)]
    public TimeSpan ReserveInterval;

    [DataField(required: true)]
    public TimeSpan SignalInterval;

    [DataField(required: true)]
    public EntProtoId Charge;

    [DataField(required: true)]
    public EntProtoId Barricade;

    [DataField(required: true)]
    public EntProtoId Gas;

    [DataField(required: true)]
    public float GasRange;
}
