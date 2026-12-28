using Content.Shared._Mono.Maintenance;
using Robust.Shared.Audio;
using Robust.Shared.Player;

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
    public SoundSpecifier MissSound = new SoundPathSpecifier("/Audio/_Mono/Effects/Machines/triple_beep.ogg");

    [DataField]
    public SoundSpecifier CompleteSound = new SoundPathSpecifier("/Audio/_Mono/Effects/Machines/twobeep_high.ogg");

    [DataField]
    public SoundSpecifier ShutdownSound = new SoundPathSpecifier("/Audio/_Mono/Effects/Machines/ekg_alert.ogg");

    [DataField]
    public SoundSpecifier RepairAlertSound = new SoundPathSpecifier("/Audio/_Mono/Effects/Machines/compbeep1.ogg");

    [DataField]
    public float RepairAlertInterval = 15f;

    public float RepairAlertElapsed;
    public float OfflineRestored;
    public bool PartialRepair;
    public float Interval => CurrentInterval ?? ServiceInterval;
    public bool Due => Runtime >= Interval;
    public int Condition => Due
        ? Math.Min(99, (int) (OfflineRestored * 100 / Interval))
        : Math.Min(PartialRepair ? 99 : 100, 100 - (int) (Runtime * 100 / Interval));
    public int MinutesLeft => (int) Math.Ceiling((Due ? OfflineRestored : Interval - Runtime) / 60f);
    internal MaintenanceService? Service;
}

internal sealed class MaintenanceService(EntityUid actor, ICommonSession session, MachineMaintenancePrototype rules)
{
    public EntityUid Actor = actor;
    public ICommonSession Session = session;
    public MachineMaintenancePrototype Rules = rules;
    public uint OpenRevision;
    public bool WindowOpen;
    public bool StartSoundPlayed;
    public EntityUid? Wrench;
    public MaintenanceSweep? Sweep;
    public MaintenanceResult Result;
    public MachineMaintenanceState? Last;
    public TimeSpan Published;
    public Queue<(MachineMaintenanceState State, TimeSpan From, TimeSpan Until)> Recent = new();
}
