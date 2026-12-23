using Content.Server.NPC.Queries.Considerations;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionTargetCon : UtilityConsideration
{
    [DataField(required: true)]
    public float DistanceWeight;

    [DataField(required: true)]
    public float BlockedScore;

    [DataField(required: true)]
    public float SwitchPenalty;
}
