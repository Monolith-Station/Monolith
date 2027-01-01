using Content.Server.GameTicking;
using Content.Server.GameTicking.Rules;
using Content.Server.Salvage;
using Content.Shared.Decals;
using Content.Shared.GameTicking.Components;
using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

[DataDefinition]
public sealed partial class DistrictBiome
{
    [DataField(required: true)]
    public ProtoId<BiomeTemplatePrototype> Template;

    [DataField]
    public ProtoId<ContentTileDefinition>? Lawn;

    [DataField]
    public EntProtoId? Tree;

    [DataField]
    public List<ProtoId<DecalPrototype>> GroundCover = new();

    [DataField]
    public bool Winter;
}

[RegisterComponent]
public sealed partial class DistrictRotationRuleComponent : Component
{
    [DataField(required: true)]
    public ProtoId<DungeonConfigPrototype> District;

    [DataField]
    public List<ProtoId<DungeonConfigPrototype>> Raids = new();

    public int NextRaid;

    [DataField(required: true)]
    public List<DistrictBiome> Biomes = new();

    public int? NextBiome;

    [DataField(required: true)]
    public TimeSpan PrepareAhead;

    [DataField(required: true)]
    public TimeSpan RetryDelay;

    [DataField(required: true)]
    public int RadiusPerParty;

    [DataField(required: true)]
    public int MapLimit;

    public TimeSpan NextCheck;
}

public sealed partial class DistrictRotationRuleSystem : GameRuleSystem<DistrictRotationRuleComponent>
{
    [Dependency] private SalvageSystem _salvage = default!;

    protected override void ActiveTick(EntityUid uid, DistrictRotationRuleComponent component,
        GameRuleComponent gameRule, float frameTime)
    {
        if (GameTicker.RunLevel != GameRunLevel.InRound || Timing.CurTime < component.NextCheck)
            return;

        component.NextCheck = Timing.CurTime + TimeSpan.FromSeconds(1);
        _salvage.RotateDistrict(component);
    }
}
