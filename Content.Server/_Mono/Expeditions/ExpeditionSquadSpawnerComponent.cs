using Content.Shared._EinsteinEngines.Language;
using Content.Shared.NPC.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent, EntityCategory("Spawner")]
public sealed partial class ExpeditionSquadSpawnerComponent : Component
{
    [DataField(required: true)]
    public List<EntProtoId<ExpeditionSoldierComponent>> Members = new();

    [DataField(required: true)]
    public int SpawnRadius;

    [DataField(required: true)]
    public ExpeditionDiscipline Discipline;

    [DataField(required: true)]
    public bool Radios;

    [DataField]
    public List<LocId>? Callsigns;

    [DataField]
    public List<ProtoId<LanguagePrototype>>? Languages;

    [DataField]
    public List<Vector2i>? Formation;

    [DataField]
    public float PatrolRange;

    [DataField]
    public bool GuardPost;

    [DataField]
    public ExpeditionRoamSettings? Roam;

    [DataField]
    public ProtoId<NpcFactionPrototype>? Faction;

    [DataField]
    public EntProtoId? Iff;

    [DataField]
    public bool KeepAwake;
}
