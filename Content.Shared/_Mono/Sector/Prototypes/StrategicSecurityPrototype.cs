using Content.Shared._Mono.Sector.Datums;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Sector.Prototypes;

[Prototype]
public sealed partial class StrategicSecurityPrototype : IPrototype
{
    public const string Outpost = "Outpost";

    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public int Slots;

    [DataField(required: true)]
    public StrategicMountRules Hardpoints = default!;

    [DataField(required: true)]
    public int RenameCostPerRadius;

    [DataField(required: true)]
    public Dictionary<StrategicInterlock, StrategicDefense> Defenses = new();

    [DataField(required: true)]
    public int BlockedCells;

    [DataField(required: true)]
    public int RouteLength;

    [DataField(required: true)]
    public int BufferSize;

    [DataField(required: true)]
    public int SequenceLength;

    [DataField(required: true)]
    public int TargetCount;

    [DataField(required: true)]
    public int MinSwitches;

    [DataField(required: true)]
    public int MaxSwitches;

    [DataField]
    public SoundSpecifier? StartSound;

    [DataField]
    public SoundSpecifier? InputSound;

    [DataField]
    public SoundSpecifier? UndoSound;

    [DataField]
    public SoundSpecifier? ChallengeSound;

    [DataField(required: true)]
    public int WarningSeconds;

    [DataField]
    public SoundSpecifier? WarningSound;

    [DataField]
    public SoundSpecifier? SuccessSound;

    [DataField]
    public SoundSpecifier? FailureSound;

    public bool CanInstall(List<StrategicInterlock> installed, StrategicInterlock kind)
    {
        if (installed.Count >= Slots || !Defenses.TryGetValue(kind, out var defense) ||
            defense.Cost <= 0 || defense.Seconds <= 0 || defense.Limit <= 0)
            return false;

        var count = 0;
        foreach (var layer in installed)
        {
            if (layer == kind && ++count >= defense.Limit)
                return false;
        }

        return true;
    }
}

[DataDefinition]
public sealed partial class StrategicDefense
{
    [DataField(required: true)]
    public int Cost;

    [DataField(required: true)]
    public int Limit;

    [DataField(required: true)]
    public int Seconds;
}
