using Content.Shared._Mono.ForceParent;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Atmos.Components;
using Content.Shared.Charges.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Whitelist;
using Robust.Shared.Audio.Systems;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using System.Diagnostics.CodeAnalysis;

namespace Content.Shared._Mono.ShipRepair;

public abstract partial class SharedShipRepairSystem : EntitySystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Dependency] protected ForceParentSystem _parent = default!;
    [Dependency] protected IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!; // .IsServer is kind of a crime but needed to not dupe code
    [Dependency] protected IPrototypeManager _proto = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedChargesSystem _charges = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] protected SharedMapSystem _map = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] protected SharedTransformSystem _transform = default!;

    private uint _revision;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ShipRepairDataComponent, ComponentGetState>(OnGetState);
        SubscribeLocalEvent<ShipRepairDataComponent, ComponentHandleState>(OnHandleState);
        InitTool();
    }

    /// <summary>
    /// Generate snapshot of grid repair data and store on grid.
    /// </summary>
    public void GenerateRepairData(EntityUid gridUid)
    {
        if (_net.IsClient || !IsLive(gridUid) || !TryComp<MapGridComponent>(gridUid, out var grid))
            return;

        var repairData = EnsureComp<ShipRepairDataComponent>(gridUid);
        var chunkSize = repairData.ChunkSize;
        var chunks = new Dictionary<Vector2i, ShipRepairChunk>();
        var prototypes = new List<EntProtoId>();
        var palette = new Dictionary<EntProtoId, int>();

        // tile snapshot
        var tiles = _map.GetAllTiles(gridUid, grid);
        while (tiles.MoveNext(out var mTileRef))
        {
            if (mTileRef == null)
                continue;
            var tileRef = mTileRef.Value;

            var gridIndices = tileRef.GridIndices;
            var chunk = GetCreateChunk(chunks, gridIndices, chunkSize);

            var rel = GetRelativeIndices(gridIndices, chunkSize);
            chunk.Tiles[rel.X + rel.Y * chunkSize] = tileRef.Tile.TypeId;
        }

        // entities snapshot
        var repairables = new HashSet<Entity<ShipRepairableComponent>>();
        _lookup.GetLocalEntitiesIntersecting(gridUid, grid.LocalAABB, repairables);
        foreach (var childEnt in repairables)
        {
            if (!IsLive(childEnt))
                continue;

            var childXform = Transform(childEnt);
            // only ents directly parented to grid and anchored
            if (childXform.ParentUid != gridUid || !childXform.Anchored)
                continue;

            var query = new ShipRepairStoreQueryEvent(true);
            RaiseLocalEvent(childEnt, ref query);
            if (!query.Repairable)
                continue;

            var maybeProtoId = childEnt.Comp.RepairTo;
            if (maybeProtoId == null)
            {
                var meta = MetaData(childEnt);
                if (meta.EntityPrototype == null)
                    continue;
                maybeProtoId = new EntProtoId(meta.EntityPrototype.ID);
            }
            var protoId = maybeProtoId.Value;

            if (!palette.TryGetValue(protoId, out var paletteIndex))
            {
                paletteIndex = prototypes.Count;
                palette.Add(protoId, paletteIndex);
                prototypes.Add(protoId);
            }

            var localPos = childXform.LocalPosition;
            var gridIndices = _map.LocalToTile(gridUid, grid, childXform.Coordinates);
            var chunk = GetCreateChunk(chunks, gridIndices, chunkSize);

            childEnt.Comp.SnapshotGrid = gridUid;
            chunk.Entities[chunk.NextUid++] = new ShipRepairEntitySpecifier
            {
                ProtoIndex = paletteIndex,
                OriginalEntity = GetNetEntity(childEnt),
                Rotation = childXform.LocalRotation,
                PipeLayer = CompOrNull<AtmosPipeLayersComponent>(childEnt)?.CurrentPipeLayer,
                LocalPosition = localPos
            };
        }

        repairData.Chunks = chunks;
        repairData.EntityPalette = prototypes;
        ResetRevision(gridUid, repairData);
    }

    public void ReleaseStoredEntity(EntityUid uid, EntityUid? depositingGrid)
    {
        if (_net.IsClient || !TryComp<ShipRepairableComponent>(uid, out var repairable) ||
            repairable.SnapshotGrid is not { } grid || grid == depositingGrid ||
            !TryComp<ShipRepairDataComponent>(grid, out var data))
            return;

        var net = GetNetEntity(uid);
        foreach (var chunk in data.Chunks.Values)
        {
            foreach (var (id, spec) in chunk.Entities)
            {
                if (spec.OriginalEntity != net)
                    continue;

                chunk.Entities.Remove(id);
                repairable.SnapshotGrid = null;
                ResetRevision(grid, data);
                return;
            }
        }
    }

    private void ResetRevision(EntityUid grid, ShipRepairDataComponent data)
    {
        data.Revision = ++_revision;
        data.FullStateTick = _timing.CurTick;
        data.Changes.Clear();
        Dirty(grid, data);
    }

    private int GetStoredTile(ShipRepairChunk chunk, Vector2i indices, int size)
    {
        var relative = GetRelativeIndices(indices, size);
        return chunk.Tiles[relative.X + relative.Y * size];
    }

    private bool TryRepairTile(Entity<MapGridComponent> grid, Vector2i indices, int stored)
    {
        if (stored == Tile.Empty.TypeId || _map.GetTileRef(grid, indices).Tile.TypeId == stored)
            return false;

        _map.SetTile(grid, grid.Comp, indices, new Tile(stored));
        return _map.GetTileRef(grid, indices).Tile.TypeId == stored;
    }

    protected Vector2i GetRepairChunkIndices(Vector2i gridIndices, int chunkSize)
    {
        var xCoord = gridIndices.X < 0 ? 1 - chunkSize + gridIndices.X : gridIndices.X;
        var yCoord = gridIndices.Y < 0 ? 1 - chunkSize + gridIndices.Y : gridIndices.Y;
        var x = xCoord / chunkSize;
        var y = yCoord / chunkSize;
        return new Vector2i(x, y);
    }

    protected Vector2i GetRelativeIndices(Vector2i gridIndices, int chunkSize)
    {
        var x = MathHelper.Mod(gridIndices.X, chunkSize);
        var y = MathHelper.Mod(gridIndices.Y, chunkSize);
        return new Vector2i(x, y);
    }

    private ShipRepairChunk GetCreateChunk(Dictionary<Vector2i, ShipRepairChunk> chunks, Vector2i gridIndices, int chunkSize)
    {
        var chunkIndices = GetRepairChunkIndices(gridIndices, chunkSize);

        if (!chunks.TryGetValue(chunkIndices, out var chunk))
        {
            chunk = new ShipRepairChunk
            {
                Tiles = new int[chunkSize * chunkSize]
            };
            Array.Fill<int>(chunk.Tiles, Tile.Empty.TypeId);
            chunks[chunkIndices] = chunk;
        }

        return chunk;
    }

    protected bool TryGetChunk(ShipRepairDataComponent data, Vector2i gridIndices, [NotNullWhen(true)] out ShipRepairChunk? chunk)
    {
        var chunkSize = data.ChunkSize;
        var chunkIndices = GetRepairChunkIndices(gridIndices, chunkSize);
        return data.Chunks.TryGetValue(chunkIndices, out chunk);
    }
}
