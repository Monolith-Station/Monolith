using System.Numerics;
using Content.Shared._EinsteinEngines.Language;
using Content.Shared.Radio;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class ExpeditionSoldierComponent : Component
{
    [DataField(required: true)]
    public EntProtoId Magazine;

    [DataField(required: true)]
    public string SlingSlot = default!;

    [DataField(required: true)]
    public TimeSpan ReloadTime;

    [DataField(required: true)]
    public TimeSpan CalloutInterval;

    [DataField(required: true)]
    public TimeSpan ManeuverInterval;

    [DataField(required: true)]
    public TimeSpan ReportLifetime;

    [DataField(required: true)]
    public TimeSpan MemoryLifetime;

    [DataField(required: true)]
    public bool Pursue;

    /// <summary>Overrides Pursue when the soldier sees a target take the stairs.</summary>
    [DataField]
    public bool? PursueStairs;

    [DataField]
    public TimeSpan StairTimeout;

    [DataField]
    public TimeSpan StairRetry;

    [DataField]
    public float BreakSeconds;

    [DataField]
    public float BreakDamage;

    internal ExpeditionStair? Pursuit;
    internal MapCoordinates DisengagedFrom;
    internal TimeSpan DisengagedUntil;

    internal bool Disengaged(MapCoordinates contact, TimeSpan now) =>
        now < DisengagedUntil && DisengagedFrom.InRange(contact, WithdrawRange);

    internal Stack<ExpeditionStair>? ReturnStairs;
    internal ExpeditionStair? Approach;
    internal EntityUid FailedRamp;
    internal TimeSpan StairDeadline;
    internal TimeSpan RetryStairsAt;
    internal TimeSpan StairAwakeUntil;
    internal bool Crossing;

    [DataField(required: true)]
    public float SearchDistance;

    [DataField(required: true)]
    public TimeSpan ReadyAimTime;

    [DataField(required: true)]
    public float MaxLeadTime;

    [DataField(required: true)]
    public float AimDeviation;

    [DataField(required: true)]
    public float MovingDeviation;

    [DataField(required: true)]
    public TimeSpan SettleTime;

    [DataField(required: true)]
    public TimeSpan CorrectionInterval;

    [DataField(required: true)]
    public float TrackingSpeed;

    [DataField(required: true)]
    public float FlankDistance;

    [DataField(required: true)]
    public float FlankAngle;

    [DataField(required: true)]
    public float FlankChance;

    [DataField(required: true)]
    public float HoldChance;

    [DataField(required: true)]
    public EntProtoId Headset;

    [DataField(required: true)]
    public ProtoId<RadioChannelPrototype> RadioChannel;

    [DataField(required: true)]
    public float HeadsetChance;

    [DataField(required: true)]
    public List<ExpeditionTraining> Training = new();

    [DataField(required: true)]
    public float HoldRange;

    [DataField(required: true)]
    public float RetreatRange;

    [DataField(required: true)]
    public float WithdrawDamage;

    [DataField(required: true)]
    public float WithdrawRange;

    [DataField(required: true)]
    public TimeSpan ThreatMemory;

    [DataField(required: true)]
    public float ForceRatio;

    public List<(EntityUid Enemy, EntityCoordinates Position, TimeSpan Until)> Threats = new();
    public TimeSpan DefensiveUntil;
    public EntityCoordinates? Refuge;
    public TimeSpan RefugeUntil;

    [DataField(required: true)]
    public int BurstSize;

    [DataField]
    public float FullAutoRange;

    [DataField]
    public TimeSpan SuppressionTime;

    [DataField]
    public int SuppressionRounds;

    [DataField]
    public float LaneWidth;

    [DataField]
    public float SuppressionRange;

    public EntityCoordinates Lane;
    public TimeSpan SuppressUntil;
    public int LaneRounds;
    internal EntityUid LaneTarget;

    [DataField(required: true)]
    public TimeSpan BurstPause;

    [DataField(required: true)]
    public TimeSpan AimTime;

    [DataField(required: true)]
    public float LaneSpread;

    [DataField(required: true)]
    public float LaneClearance;

    [DataField(required: true)]
    public float ShotRadius;

    [DataField(required: true)]
    public float MuzzleClearance;

    [DataField(required: true)]
    public float BeyondTarget;

    [DataField(required: true)]
    public float StepDistance;

    [DataField(required: true)]
    public float StepTolerance;

    [DataField(required: true)]
    public TimeSpan MoveInterval;

    [DataField(required: true)]
    public TimeSpan LaneRetry;

    [DataField(required: true)]
    public TimeSpan DetourRetry;

    [DataField(required: true)]
    public float Variation;

    [DataField(required: true)]
    public TimeSpan CombatInterval;

    [DataField(required: true)]
    public float ApproachSpread;

    [DataField(required: true)]
    public float ReloadStep;

    [DataField(required: true)]
    public float CoverValue;

    [DataField(required: true)]
    public float MoveCost;

    [DataField(required: true)]
    public float PathClearance;

    [DataField(required: true)]
    public float PositionSpacing;

    [DataField(required: true)]
    public float QueueGap;

    [DataField(required: true)]
    public float SlipLookahead;

    [DataField(required: true)]
    public float EdgeLookahead;

    [DataField(required: true)]
    public TimeSpan AirInterval;

    [DataField(required: true)]
    public float MinimumOxygen;

    [DataField(required: true)]
    public float AirContamination;

    public TimeSpan CheckAir;
    public EntityUid ConnectedTank;
    public TimeSpan CloudUntil;

    [DataField(required: true)]
    public TimeSpan FootingInterval;

    [DataField(required: true)]
    public List<LocId> ReloadLines = new();

    [DataField(required: true)]
    public List<LocId> ContactLines = new();

    [DataField(required: true)]
    public List<LocId> BlockedLines = new();

    [DataField(required: true)]
    public List<LocId> FlankLines = new();

    [DataField(required: true)]
    public List<LocId> AdvanceLines = new();

    [DataField]
    public ExpeditionSenses? Senses;

    public EntityUid LightTarget;
    public MapCoordinates LightPosition;
    public TimeSpan LightCheck;
    public bool Lit;
    public bool HeardOnly;
    public TimeSpan IncomingUntil;
    public EntityUid? HeardDoor;
    public TimeSpan CheckDoorAt;

    [DataField]
    public ExpeditionGrenade? Grenade;

    [DataField]
    public float FuseMargin;

    [DataField]
    public Dictionary<EntProtoId, float>? Throwbacks;

    [DataField]
    public ExpeditionCharge? Charge;

    [DataField]
    public EntProtoId? Sidearm;

    [DataField]
    public float SidearmRange;

    public EntityUid SidearmItem;

    [DataField]
    public EntProtoId? Dressing;

    [DataField]
    public int DressingCount = 1;

    [DataField]
    public EntProtoId? Mesh;

    [DataField]
    public int MeshCount = 1;

    [DataField]
    public EntProtoId? Defibrillator;

    [DataField]
    public EntProtoId? Flare;

    public EntityUid DefibrillatorItem;
    public EntityUid FlareItem;
    public TimeSpan NextFlare;
    public TimeSpan NextCasualtyScan;
    public EntityUid DressingItem;
    public EntityUid MeshItem;
    public EntityUid TreatmentItem;
    public TimeSpan NextTreatment;
    public TimeSpan UnderFireUntil;
    public TimeSpan CounterfireUntil;
    public EntityUid CounterfireTarget;
    internal ExpeditionRescue? Rescue;
    internal ExpeditionRescue? Covering;
    public TimeSpan NextRescue;

    [DataField]
    public string RigSlot = "belt";

    public EntityUid ChargeItem;
    internal ExpeditionBreach? Breach;

    [DataField(required: true)]
    public float ThrowMargin;

    [DataField(required: true)]
    public float ThrowSpacing;

    [DataField(required: true)]
    public float BankReturn;

    [DataField(required: true)]
    public float BankSlope;

    [DataField(required: true)]
    public float DangerRange;

    [DataField(required: true)]
    public float FireClearance;

    [DataField(required: true)]
    public float RollStacks;

    [DataField(required: true)]
    public TimeSpan RollRecovery;

    [DataField(required: true)]
    public TimeSpan DetourTime;

    [DataField(required: true)]
    public TimeSpan DetourMemory;

    [DataField(required: true)]
    public float DetourCost;

    private EntityCoordinates _blockedStep;
    private TimeSpan _blockedAt;

    internal void RememberBlockedStep(EntityCoordinates step, TimeSpan stuckSince, TimeSpan now)
    {
        if (_blockedAt > stuckSince)
            return;

        _blockedStep = step;
        _blockedAt = now;
    }

    internal EntityCoordinates? BlockedStep(TimeSpan now) =>
        _blockedStep.EntityId.IsValid() && now < _blockedAt + DetourMemory ? _blockedStep : null;

    public TimeSpan RollAfter;
    public TimeSpan SteerUntil;
    public Vector2 SteerDirection;
    public TimeSpan CheckDanger;
    public TimeSpan EscapeUntil;

    public EntityUid GrenadeItem;
    public EntityCoordinates GrenadeContact;
    public TimeSpan GrenadeSeen;
    public EntityCoordinates? CornerLanding;
    public EntityCoordinates? PrimedLanding;
    public EntityUid LastEnemy;
    public TimeSpan ContactSince;
    public bool RequestedBreach;
    public TimeSpan AssaultUntil;
    public TimeSpan CheckBreachAt;
    public TimeSpan NextThrow;
    public TimeSpan GearReady;
    public TimeSpan NextCallout;
    public TimeSpan NextManeuver;
    public LocId? Callsign;
    public LocId? LastCallout;
    public TimeSpan HoldUntil;
    public TimeSpan ReportUntil;
    public MapCoordinates Report;
    public MapCoordinates Observer;
    public MapCoordinates LastKnown;
    public Vector2 LastDirection;
    public TimeSpan AlertUntil;
    public ExpeditionSearch Search;
    public TimeSpan RecheckAt;
    public int AnglesTried;
    public int SearchSide;
    public EntityUid Contact;
    public TimeSpan NextShot;
    public TimeSpan LastSample;
    public TimeSpan CorrectAimAt;
    public EntityUid AimGrid;
    public Vector2 SamplePosition;
    public Vector2 EstimatedVelocity;
    public float AimBias;
    public TimeSpan NextMove;
    public TimeSpan NextDetour;
    public bool LaneBlocked;
    public MapCoordinates? FiringPosition;
    public int Shots;
    public int BurstLimit;
    public float ApproachBias;
    public Vector2 LastStep;
    public TimeSpan ReconsiderAt;
    public EntityUid SlungGun;
    public EntityUid DroppedGun;
    public EntityCoordinates DropPosition;
    public TimeSpan DroppedAt;
    public TimeSpan NextPickup;
    public TimeSpan CheckFooting;
    public float WalkFraction;
    public EntityUid ReloadGun;
    public EntityUid ReloadMagazine;
    public TimeSpan ReloadEnd;

    /// <summary>
    /// The paused district job will issue this soldier's gear after map init.
    /// </summary>
    internal bool DeferEquipment;

    public ExpeditionSquad? Squad;
    public int PatrolOrder = -1;
    public TimeSpan PatrolDeadline;
    internal TimeSpan RetryPatrolAt;

    [DataField]
    public ExpeditionAssault? Assault;

    public EntityUid ObservedWeapon;
    public EntityUid FocusTarget;
    public TimeSpan PressUntil;
    public TimeSpan EntryAt;
    public TimeSpan EntryUntil;
    public EntityCoordinates? ExposedAt;
    public TimeSpan AvoidUntil;
}

[DataDefinition]
public sealed partial class ExpeditionAssault
{
    [DataField(required: true)]
    public float LateralValue;

    [DataField(required: true)]
    public float FocusBonus;

    [DataField(required: true)]
    public TimeSpan PushTime;

    [DataField(required: true)]
    public TimeSpan BoundTime;
}

[DataDefinition]
public sealed partial class ExpeditionTraining
{
    [DataField(required: true)]
    public ExpeditionDiscipline Discipline;

    [DataField(required: true)]
    public TimeSpan ReactionDelay;

    [DataField(required: true)]
    public float BurstScale;

    [DataField(required: true)]
    public float SpreadLimit;

    [DataField(required: true)]
    public float AimScale;

    [DataField(required: true)]
    public float LeadFraction;
}

public enum ExpeditionSearch : byte
{
    None,
    Approach,
    Peek,
    CheckCorner,
    Angle,
    Watch,
}

public enum ExpeditionDiscipline : byte
{
    Open,
    Standard,
    PositionsOnly,
    Random,
}

public enum ExpeditionManeuver : byte
{
    Bound,
    Crossfire,
    Hold,
}

public sealed class ExpeditionSquad(ExpeditionTraining training, bool radios)
{
    public ExpeditionTraining Training = training;
    public bool Radios = radios;
    public ProtoId<LanguagePrototype>? Language;
    public bool KeepAwake;
    public ExpeditionManeuver Maneuver;
    public TimeSpan ManeuverUntil;
    public EntityUid Mover;
    public TimeSpan BoundUntil;
    public int MovingPair;
    public TimeSpan SwapAt;
    public int FlankSide;
    public TimeSpan NextThrow;
    public TimeSpan NextFlare;
    public List<EntityUid> Members = new();
    internal ExpeditionPatrol? Patrol;
}
