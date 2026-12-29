using Content.Shared._Mono.Grid;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.Drydock;

[DataDefinition]
[Serializable, NetSerializable]
public sealed partial class DrydockRepairDamageTier
{
    [DataField]
    public float MinProgress;

    [DataField]
    public float MaxProgress = 1f;

    [DataField]
    public ProtoId<GridModificationPrototype>? Modifier;
}
