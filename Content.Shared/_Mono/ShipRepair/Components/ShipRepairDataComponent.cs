using Content.Shared.Atmos.Components;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;
using System.Numerics;

namespace Content.Shared._Mono.ShipRepair.Components;

[RegisterComponent, NetworkedComponent]
public sealed partial class ShipRepairDataComponent : Component
{
    /// <summary>
    /// N to use for the NxN chunks.
    /// </summary>
    [DataField]
    public int ChunkSize = 5;

    [DataField]
    public Dictionary<Vector2i, ShipRepairChunk> Chunks = new();

    /// <summary>
    /// A map of index to EntProtoId to not have to store a whole string for each repairable entity.
    /// </summary>
    [DataField]
    public List<EntProtoId> EntityPalette = new();

    /// <summary>
    /// Identifies the snapshot that owns the chunk-local IDs and palette indices.
    /// </summary>
    public uint Revision;

    /// <summary>
    /// Requests at or before this tick need the full snapshot instead of identity changes.
    /// </summary>
    internal GameTick FullStateTick;
    internal List<(GameTick Tick, ShipRepairUpdate Update)> Changes = new();
}

[DataDefinition, Serializable, NetSerializable]
public sealed partial class ShipRepairChunk
{
    /// <summary>
    /// Flattened array of tiles for this chunk. Access via x + y * size.
    /// </summary>
    [DataField]
    public int[] Tiles = default!;

    /// <summary>
    /// Dictionary of uid -> repair specifier to be able to uniquely refer to entities to repair.
    /// </summary>
    [DataField]
    public Dictionary<int, ShipRepairEntitySpecifier> Entities = new();

    [DataField]
    public int NextUid = 0;
}

[DataDefinition, Serializable, NetSerializable]
public partial struct ShipRepairEntitySpecifier
{
    /// <summary>
    /// Index pointing to <see cref="ShipRepairDataComponent.EntityPalette"/>.
    /// </summary>
    [DataField]
    public int ProtoIndex;

    /// <summary>
    /// Grid-relative position.
    /// </summary>
    [DataField]
    public Vector2 LocalPosition;

    [DataField]
    public Angle Rotation;

    [DataField]
    public AtmosPipeLayer? PipeLayer;

    /// <summary>
    /// Original entity this was snapshotted from.
    /// </summary>
    [DataField]
    public NetEntity? OriginalEntity;
}
