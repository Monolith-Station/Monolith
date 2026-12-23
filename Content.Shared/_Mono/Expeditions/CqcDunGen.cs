using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Expeditions;

public sealed partial class CqcDunGen : IDunGenLayer
{
    [DataField(required: true)]
    public ProtoId<DungeonConfigPrototype> Warehouse;

    [DataField(required: true)]
    public int Bay;

    [DataField(required: true)]
    public float DoorChance;

    [DataField(required: true)]
    public float WindowChance;
}
