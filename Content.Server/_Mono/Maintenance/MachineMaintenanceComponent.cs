using Content.Shared._Mono.Maintenance;
using Robust.Shared.Audio;

namespace Content.Server._Mono.Maintenance;

[RegisterComponent]
public sealed partial class MachineMaintenanceComponent : Component
{
    [DataField]
    public float ServiceInterval = 1200f;

    [DataField]
    public float ServiceIntervalVariance;

    [DataField]
    public float? CurrentInterval;

    [DataField]
    public bool WearOnUse;

    [DataField]
    public float Runtime;

    [DataField]
    public SoundSpecifier WrenchSound = new SoundPathSpecifier("/Audio/Items/ratchet.ogg");

    [DataField]
    public SoundSpecifier MissSound = new SoundPathSpecifier("/Audio/Machines/buzz-two.ogg");

    [DataField]
    public SoundSpecifier CompleteSound = new SoundPathSpecifier("/Audio/Machines/high_tech_confirm.ogg");

    [DataField]
    public SoundSpecifier ShutdownSound = new SoundPathSpecifier("/Audio/Machines/scanbuzz.ogg");

    public float Interval => CurrentInterval ?? ServiceInterval;
    public bool Due => Runtime >= Interval;
    public int Condition => Due ? 0 : 100 - (int) (Runtime * 100 / Interval);
    public int MinutesLeft => (int) Math.Ceiling(Math.Max(0, Interval - Runtime) / 60f);
    public EntityUid? Operator;
    public MaintenanceSweep? Sweep;
}
