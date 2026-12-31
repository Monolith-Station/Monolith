using Content.Shared.EntityTable;
using Content.Shared.Procedural;
using Content.Shared.Salvage.Expeditions;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Expeditions;

public sealed partial class SharedDistrictDunGen : IDunGenLayer
{
    [DataField(required: true)]
    public ProtoId<DungeonConfigPrototype> Raid;

    [DataField]
    public DistrictLevels? Levels;

    [DataField(required: true)]
    public ProtoId<EntityTablePrototype> Cargo;

    [DataField]
    public Dictionary<EntProtoId, ProtoId<EntityTablePrototype>> Stock = new();

    [DataField(required: true)]
    public TimeSpan Duration;

    [DataField(required: true)]
    public TimeSpan MusicLead;

    [DataField(required: true)]
    public SoundSpecifier CountdownMusic = default!;

    [DataField(required: true)]
    public int ShopInterval;

    [DataField(required: true)]
    public int IndoorWanderers;

    [DataField(required: true)]
    public float IndoorChance;

    [DataField(required: true)]
    public TimeSpan Startup;

    [DataField(required: true)]
    public TimeSpan Travel;

    [DataField(required: true)]
    public TimeSpan ExitMargin;

    [DataField(required: true)]
    public float Clearance;

    [DataField(required: true)]
    public TimeSpan DistressCooldown;

    [DataField(required: true)]
    public float ReturnDistance;

    [DataField(required: true)]
    public int Lanes;

    [DataField(required: true)]
    public List<EntProtoId> Reinforcements = new();

    [DataField(required: true)]
    public Vector2i ReinforcementSeconds;

    [DataField(required: true)]
    public TimeSpan ReinforcementRetry;

    [DataField(required: true)]
    public float ReinforcementClearance;

    [DataField(required: true)]
    public int ScavengerLimit;

    [DataField(required: true)]
    public EntProtoId ResearchManifest;

    [DataField(required: true)]
    public EntProtoId SurplusManifest;

    [DataField(required: true)]
    public EntProtoId FreightManifest;

    [DataField(required: true)]
    public TimeSpan FreightDelay;

    [DataField(required: true)]
    public Dictionary<DistrictOrders, int> ContractRewards = new();

    [DataField(required: true)]
    public DistrictRisks Risks = default!;

    [DataField(required: true)]
    public int ThirdContractPopulation;

    [DataField(required: true)]
    public EntProtoId Relay;

    [DataField(required: true)]
    public EntProtoId Override;

    [DataField(required: true)]
    public EntProtoId Jammer;

    [DataField(required: true)]
    public EntProtoId Safe;

    [DataField(required: true)]
    public EntProtoId Charge;

    [DataField]
    public DistrictDispatch? Dispatch;

    [DataField]
    public EntProtoId? TriageRepairPost;

    [DataField]
    public EntProtoId? MessRationLocker;

    [DataField]
    public EntProtoId? FoundryPress;

    [DataField]
    public EntProtoId? FoundryNote;

    /// <summary>
    /// One part on the bench next to the wreck in each odd-numbered works bay, in order.
    /// </summary>
    [DataField]
    public List<EntProtoId> FoundrySpares = new();

    [DataField]
    public EntProtoId? CompressionBed;

    [DataField]
    public EntProtoId? CordonNote;

    [DataField]
    public EntProtoId? MusterBell;

    [DataField]
    public EntProtoId? BunkDispatch;

    [DataField]
    public EntProtoId? PantryDispatch;

    [DataField(required: true)]
    public TimeSpan RelayTime;

    [DataField(required: true)]
    public float RelayRange;

    [DataField(required: true)]
    public TimeSpan SafeTime;

    [DataField(required: true)]
    public TimeSpan OverrideDelay;

    [DataField(required: true)]
    public TimeSpan OverrideWindow;
}

[DataDefinition]
public sealed partial class DistrictDispatch
{
    [DataField(required: true)]
    public EntProtoId Sheet;

    [DataField(required: true)]
    public EntProtoId Tag;

    [DataField(required: true)]
    public EntProtoId Crate;

    [DataField(required: true)]
    public int Items;

    [DataField(required: true)]
    public float MinDistance;
}
