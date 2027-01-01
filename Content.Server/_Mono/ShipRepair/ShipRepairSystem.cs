using Content.Server._Mono.Sector.Drydock;
using Content.Server._NF.Shipyard;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Atmos.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.ShipRepair;

public sealed partial class ShipRepairSystem : SharedShipRepairSystem
{
    [Dependency] private DrydockSystem _drydock = default!;
    [Dependency] private SharedEyeSystem _eye = default!;
    [Dependency] private AtmosPipeLayersSystem _layers = default!;
    [Dependency] private PipeRestrictOverlapSystem _overlap = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ShuttleComponent, ShipBoughtEvent>(OnShipBought);
        SubscribeLocalEvent<InitRepairSnapshotComponent, MapInitEvent>(OnInitSnapshot);

        InitCommands();
        InitGhosts();
    }

    public EntityUid? ReinstateEntity(Entity<ShipRepairDataComponent> grid, ShipRepairEntitySpecifier spec)
    {
        if (!IsLive(grid) || !TryComp<MapGridComponent>(grid, out var map) || !TryGetPrototype(grid.Comp, spec, out var proto))
            return null;

        var tile = _map.LocalToTile(grid, map, new EntityCoordinates(grid, spec.LocalPosition));
        var key = GetRepairChunkIndices(tile, grid.Comp.ChunkSize);
        if (!grid.Comp.Chunks.TryGetValue(key, out var chunk) || _map.GetTileRef(grid, map, tile).Tile.IsEmpty)
            return null;

        foreach (var (id, current) in chunk.Entities)
        {
            if (current.OriginalEntity != spec.OriginalEntity || current.ProtoIndex != spec.ProtoIndex ||
                current.LocalPosition != spec.LocalPosition || current.Rotation != spec.Rotation || current.PipeLayer != spec.PipeLayer)
                continue;

            if (TryGetEntity(current.OriginalEntity, out var original) && IsLive(original.Value) ||
                !TrySpawnRepair((grid, map), current, proto, out var spawned))
                return null;

            if (!HasRequiredMount(spawned))
            {
                QueueDel(spawned);
                return null;
            }

            RecordRepair(grid.Comp, key, id, GetNetEntity(spawned));
            Dirty(grid);
            return spawned;
        }

        return null;
    }

    protected override bool PrepareRepair(EntityUid uid, ShipRepairEntitySpecifier spec)
    {
        if (!_drydock.PrepareRepairedEquipment(uid))
            return false;

        if (spec.PipeLayer is not { } layer)
            return true;

        if (!TryComp<AtmosPipeLayersComponent>(uid, out var pipe))
            return false;

        if (pipe.CurrentPipeLayer != layer)
            _layers.SetPipeLayer((uid, pipe), layer);

        return pipe.CurrentPipeLayer == layer && (!HasComp<PipeRestrictOverlapComponent>(uid) || !_overlap.CheckOverlap(uid));
    }

    private void OnShipBought(Entity<ShuttleComponent> ent, ref ShipBoughtEvent ev)
    {
        GenerateRepairData(ent);
    }

    private void OnInitSnapshot(Entity<InitRepairSnapshotComponent> ent, ref MapInitEvent ev)
    {
        GenerateRepairData(ent);
    }
}
