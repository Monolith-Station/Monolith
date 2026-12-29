using System.Numerics;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Crocus;

[Prototype]
public sealed partial class CrocusCivilianSitePrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;

    [DataField(required: true)] public ProtoId<JobPrototype> Job;
    [DataField(required: true)] public Vector2i BreakerTile;
    [DataField(required: true)] public Box2 Shelter;
    [DataField(required: true)] public EntProtoId Siren;
    [DataField(required: true)] public Vector2 ShelterSiren;
    [DataField(required: true)] public Vector2 HospitalSiren;
    [DataField(required: true)] public EntProtoId Bed;
    [DataField(required: true)] public Vector2 Triage;
    [DataField(required: true)] public Dictionary<EntProtoId, Vector2> Supplies = new();
    [DataField(required: true)] public int MinimumDamage;
    [DataField(required: true)] public TimeSpan KeepPowered;
    [DataField(required: true)] public TimeSpan EvacuationLeadTime;
}
