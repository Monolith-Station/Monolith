using Content.Shared.Procedural;
using Content.Shared.Weather;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Expeditions;

public sealed partial class DistrictRaidDunGen : IDunGenLayer
{
    [DataField(required: true)]
    public ProtoId<DungeonConfigPrototype> District;

    [DataField]
    public List<ProtoId<WeatherPrototype>> Weather = new();

    [DataField]
    public Vector2i DrySeconds;

    [DataField]
    public Vector2i RainSeconds;

    [DataField(required: true)]
    public EntProtoId WestPatrol;

    [DataField(required: true)]
    public EntProtoId EastPatrol;

    [DataField(required: true)]
    public EntProtoId NorthPatrol;

    [DataField(required: true)]
    public EntProtoId SouthPatrol;

    [DataField]
    public List<EntProtoId> Wanderers = new();
}
