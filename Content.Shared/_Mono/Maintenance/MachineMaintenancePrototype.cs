using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Maintenance;

[Prototype]
public sealed partial class MachineMaintenancePrototype : IPrototype
{
    public const string Standard = "Standard";

    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public float RepairSeconds;

    [DataField(required: true)]
    public float HitFraction;

    [DataField(required: true)]
    public float MinimumFill;

    [DataField(required: true)]
    public float SweepSeconds;

    [DataField(required: true)]
    public TimeSpan StartDelay;

    [DataField(required: true)]
    public TimeSpan HitDelay;

    [DataField(required: true)]
    public TimeSpan MissDelay;

    [DataField(required: true)]
    public TimeSpan InputGrace;

    [DataField(required: true)]
    public TimeSpan MaxInputAge;

    [DataField(required: true)]
    public TimeSpan RefreshInterval;

    [DataField]
    public SoundSpecifier? StartSound;
}
