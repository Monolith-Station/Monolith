using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Shared._Mono.Crocus;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Crocus;

[RegisterComponent]
public sealed partial class CrocusOperationsComponent : Component
{
    [DataField(required: true)] public EntProtoId Relay;
    [DataField(required: true)] public EntProtoId Canister;
    [DataField(required: true)] public TimeSpan RoundDuration;
    [DataField(required: true)] public TimeSpan Duration;
    [DataField(required: true)] public TimeSpan HoldInterval;
    [DataField(required: true)] public TimeSpan CaptureTime;
    [DataField(required: true)] public TimeSpan Fuse;
    [DataField(required: true)] public int DemolitionPoints;
    [DataField(required: true)] public int ShipmentSize;
    [DataField(required: true)] public float Radius;
    [DataField(required: true)] public Vector2i BreakerTile;
    [DataField(required: true)] public Dictionary<CrocusMission, List<CrocusSite>> Sites = new();

    [DataField(required: true)] public EntProtoId<ExpeditionSquadSpawnerComponent> TsfSquad;
    [DataField(required: true)] public EntProtoId<ExpeditionSquadSpawnerComponent> PdvSquad;
    [DataField(required: true)] public int TeamSize;
    [DataField(required: true)] public int MaxSquads;
    [DataField(required: true)] public TimeSpan WaveInterval;
    [DataField(required: true)] public float ReturnFireRange;
    [DataField(required: true)] public float NearMissRadius;

    public TimeSpan NextWave;
    public EntityUid Map;
    public Dictionary<string, CrocusMapLayer> MapLayers = new();
    public EntityUid Breaker;
    public EntityUid? Target;
    public List<CrocusMission> Remaining = new();
    public List<CrocusSite> Targets = new();
    public CrocusMission Mission;
    public CrocusSite Site = default!;
    public TimeSpan Deadline;
    public TimeSpan EvacuationAt = TimeSpan.MaxValue;
    public TimeSpan NextCheck;
    public TimeSpan? Detonation;
    public CrocusTeamTotals? OwnerTeam;
    public bool Contested;
    public int Delivered;
    public int Destroyed;
    public HashSet<EntityUid> Viewers = new();

    public CrocusOrders Orders => new(Mission, HoldInterval, Radius, ShipmentSize, Fuse, DemolitionPoints);
}

[DataDefinition]
public sealed partial class CrocusSite
{
    [DataField(required: true)] public LocId Name;
    [DataField(required: true)] public Vector2 Position;
    [DataField] public int Level;
}

[RegisterComponent, UnsavedComponent]
public sealed partial class CrocusTargetComponent : Component
{
    public EntityUid Rule;
    public TimeSpan LastCapture;
}

[RegisterComponent]
public sealed partial class CrocusRelayTrackerComponent : Component;

[RegisterComponent]
public sealed partial class CrocusInfantryComponent : Component
{
    [DataField] public bool Tsf;
}

[RegisterComponent]
public sealed partial class CrocusDockworkerComponent : Component
{
    public EntityUid Rule;
}
