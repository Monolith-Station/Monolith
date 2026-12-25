using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Expeditions;

public sealed partial class SharedDistrictDunGen : IDunGenLayer
{
    [DataField(required: true)]
    public ProtoId<DungeonConfigPrototype> Raid;

    [DataField(required: true)]
    public TimeSpan Duration;

    [DataField(required: true)]
    public TimeSpan Startup;

    [DataField(required: true)]
    public TimeSpan Travel;

    [DataField(required: true)]
    public TimeSpan ExitMargin;

    [DataField(required: true)]
    public float Clearance;

    [DataField(required: true)]
    public float ReturnDistance;

    [DataField(required: true)]
    public int Lanes;

    [DataField(required: true)]
    public EntProtoId ResearchManifest;

    [DataField(required: true)]
    public EntProtoId SurplusManifest;

    [DataField(required: true)]
    public EntProtoId FreightManifest;

    [DataField(required: true)]
    public TimeSpan FreightDelay;

    [DataField(required: true)]
    public int ContractReward;
}
