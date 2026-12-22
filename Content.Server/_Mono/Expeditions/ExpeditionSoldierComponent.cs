using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class ExpeditionSoldierComponent : Component
{
    [DataField(required: true)]
    public EntProtoId Magazine;

    [DataField(required: true)]
    public TimeSpan ReloadTime;

    [DataField(required: true)]
    public TimeSpan CalloutInterval;

    [DataField(required: true)]
    public float HoldRange;

    [DataField(required: true)]
    public float RetreatRange;

    [DataField(required: true)]
    public int BurstSize;

    [DataField(required: true)]
    public TimeSpan BurstPause;

    [DataField(required: true)]
    public TimeSpan AimTime;

    [DataField(required: true)]
    public float LaneSpread;

    [DataField(required: true)]
    public float LaneClearance;

    [DataField(required: true)]
    public float StepDistance;

    [DataField(required: true)]
    public float StepTolerance;

    [DataField(required: true)]
    public TimeSpan MoveInterval;

    [DataField(required: true)]
    public TimeSpan LaneRetry;

    [DataField(required: true)]
    public List<LocId> ReloadLines = new();

    [DataField(required: true)]
    public List<LocId> ContactLines = new();

    [DataField(required: true)]
    public List<LocId> BlockedLines = new();

    public EntityUid Contact;
    public TimeSpan NextShot;
    public TimeSpan NextMove;
    public int Shots;
    public EntityUid ReloadGun;
    public EntityUid ReloadMagazine;
    public TimeSpan ReloadEnd;
    public ExpeditionSquad? Squad;
}

public sealed class ExpeditionSquad
{
    public TimeSpan NextCallout;
    public LocId? LastCallout;
    public EntityUid Moving;
    public TimeSpan MoveUntil;
}
