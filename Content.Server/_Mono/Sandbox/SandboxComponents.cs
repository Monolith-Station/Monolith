using System.Numerics;
using Content.Shared._Mono.Sandbox;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sandbox;

[RegisterComponent]
public sealed partial class SandboxPlannerComponent : Component
{
    [DataField(required: true)] public SandboxCosts Costs = default!;
    [DataField] public EntProtoId Launcher = "WeaponTurretSandbox";
    [DataField] public float Range = 24000;
    [DataField] public int MaxActive = 32;
    [DataField] public TimeSpan Refresh = TimeSpan.FromSeconds(0.5);
    [DataField] public TimeSpan AimInterval = TimeSpan.FromSeconds(0.08);
    [DataField] public TimeSpan CommandInterval = TimeSpan.FromSeconds(0.2);
    public int Revision;
    public int NextFlight;
    public TimeSpan NextUpdate;
    public TimeSpan NextAim;
    public TimeSpan NextCommand;
    public HashSet<EntityUid> Missiles = new();
}

[RegisterComponent]
public sealed partial class SandboxPayloadComponent : Component
{
    [DataField(required: true)] public SandboxRound Round;
}

[RegisterComponent]
public sealed partial class SandboxMissileComponent : Component
{
    [DataField] public float TerminalRange = 1250;
    [DataField] public float StraightRange = 240;
    [DataField] public float WeaveAngle = 18;
    [DataField] public float WeavePeriod = 1.1f;
    [DataField] public float Spacing = 30;
    [DataField] public float OrbitRadius = 650;
    [DataField] public float WaypointRadius = 140;
    [DataField] public float AcquisitionRadius = 1800;
    [DataField] public float ActiveSensitivity = 180;
    [DataField] public float InfraredSensitivity = 3;
    [DataField] public float PassiveSensitivity = 50;
    [DataField] public float ScanArc = 150;
    [DataField] public float SeekerShutdownChance = 0.8f;
    [DataField] public int Countermeasures;
    [DataField] public EntProtoId Decoy = "SandboxDecoy";
    [DataField] public float DecoyInterval = 0.45f;
    [DataField] public int DecoyBurst;
    [DataField] public float DecoyCooldown;
    [DataField] public int DecoyLimit;
    public int BurstLeft;
    [DataField] public float DecoySpeed = 70;
    [DataField] public float DecoyCaptureRange = 850;
    [DataField] public float DecoyChance = 0.8f;
    public SandboxFlight? Flight;
    public int Load;
    public SandboxRound Round;
    public SandboxPhase Phase;
    public SandboxMode Mode;
    public int Slot;
    public int Waypoint;
    public bool Released;
    public bool Holding;
    public float? Despawn;
    public bool Interference;
    public bool Blind;
    public bool Threat;
    public float NextDecoy;
    public TimeSpan FlareUntil;
    public EntityUid? Assigned;
    public int Rank;
    public int GroupSize;
    public EntityUid? Target;
    public Vector2 LastPoint;
    public Vector2 LastVelocity;
    public TimeSpan LastSeen;
    public bool Tracking;
    public float Spread;
}

public sealed class SandboxFlight(EntityUid console, EntityUid host, MapId map, int number, SandboxPlan plan,
    int perMissile, SandboxCosts costs, TimeSpan refresh)
{
    public int PerMissile = perMissile;
    public SandboxCosts Costs = costs;
    public TimeSpan Refresh = refresh;
    public EntityUid Console = console;
    public EntityUid Host = host;
    public MapId Map = map;
    public int Number = number;
    public SandboxPlan Plan = plan;
    public int Load;
    public bool Offline;
    public Vector2 Aim = plan.Aim;
    public Vector2? Rally;
    public bool Split;
    public List<EntityUid> Members = new();
    public Dictionary<EntityUid, SandboxReturn> Contacts = new();
    public HashSet<EntityUid> Excluded = new();
    public List<EntityUid> Targets = new();
    public int[] Counts = new int[SandboxPlan.MaxSalvo];
}

public record struct SandboxReturn(Vector2 Position, Vector2 Velocity, float Width, float Score);
