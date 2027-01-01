using Content.Shared._Mono.Engineering;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.DoAfter;
using Content.Shared.Mobs.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.ShipRepair;

[RegisterComponent]
public sealed partial class TemporaryHullSealComponent : Component
{
    public int OriginalIndex;
    public uint Revision;
}

[Serializable, NetSerializable]
public sealed partial class ApplyHullSealEvent : SimpleDoAfterEvent
{
    public NetEntity Grid;
    public Vector2i Tile;
    public uint Revision;
}

public abstract partial class SharedShipRepairSystem
{
    [Dependency] private ITileDefinitionManager _tileDefs = default!;

    private void OnSeal(Entity<ShipRepairToolComponent> tool, ref SealBreachEvent args)
    {
        if (!TryComp<WorkPlannerComponent>(tool, out var settings) ||
            !TryComp<ShipRepairDataComponent>(args.Grid, out var data) ||
            !CanSeal(tool, args.User, args.Grid, args.Tile, settings, data, out _))
        {
            _popup.PopupEntity(Loc.GetString("mmc-plan-no-breach"), tool, args.User);
            return;
        }
        var ev = new ApplyHullSealEvent { Grid = GetNetEntity(args.Grid), Tile = args.Tile, Revision = data.Revision };
        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, settings.SealTime, ev, tool, used: tool)
        {
            BreakOnDamage = true,
            BreakOnMove = true,
            BreakOnHandChange = true,
            NeedHand = true,
        });
    }

    private bool CanSeal(Entity<ShipRepairToolComponent> tool, EntityUid user, EntityUid uid, Vector2i tile,
        WorkPlannerComponent settings, ShipRepairDataComponent data, out int original)
    {
        original = -1;
        if (settings.Seal == null || !_interaction.TryGetUsedEntity(user, out var used) || used != tool.Owner ||
            !TryComp<MapGridComponent>(uid, out var map) || !CanRepairGrid(uid, tool) ||
            !TryGetChunk(data, tile, out var chunk) || !CanReachPlanTile(user, (uid, map), tile) ||
            GetStoredTile(chunk, tile, data.ChunkSize) == Tile.Empty.TypeId || _charges.HasInsufficientCharges(tool, settings.SealCost))
            return false;
        var center = _map.GridTileToLocal(uid, map, tile);
        if (_lookup.GetEntitiesInRange<MobStateComponent>(center, 0.42f, LookupFlags.Dynamic).Count > 0)
            return false;
        foreach (var entity in _map.GetAnchoredEntities((uid, map), tile))
        {
            if (HasComp<TemporaryHullSealComponent>(entity))
                return false;
        }
        var plan = new ShipRepairDoAfterEvent { LocalClick = center.Position, TargetGridIndices = tile };
        var exists = false;
        foreach (var spec in chunk.Entities.Values)
        {
            if (!TryGetPrototype(data, spec, out var proto) || !proto.Components.ContainsKey("Airtight") ||
                !proto.Components.ContainsKey("Occluder") ||
                !TryGetCandidate(tool, (uid, map), data, chunk, plan, spec, ref exists, out _, out _))
                continue;
            original = spec.ProtoIndex;
            return true;
        }
        return false;
    }

    private void OnSealFinished(Entity<ShipRepairToolComponent> tool, ref ApplyHullSealEvent args)
    {
        if (_net.IsClient || args.Cancelled || args.Handled || !TryGetEntity(args.Grid, out var grid) ||
            !TryComp<WorkPlannerComponent>(tool, out var settings) || settings.Seal is not { } prototype ||
            !TryComp<ShipRepairDataComponent>(grid, out var data) || data.Revision != args.Revision ||
            !TryComp<MapGridComponent>(grid, out var map) ||
            !CanSeal(tool, args.User, grid.Value, args.Tile, settings, data, out var original))
            return;
        if (_map.GetTileRef(grid.Value, map, args.Tile).Tile.IsEmpty)
            _map.SetTile(grid.Value, map, args.Tile, new Tile(_tileDefs["FloorMetalFoam"].TileId));
        var seal = SpawnAttachedTo(prototype, _map.GridTileToLocal(grid.Value, map, args.Tile));
        var patch = Comp<TemporaryHullSealComponent>(seal);
        patch.OriginalIndex = original;
        patch.Revision = data.Revision;
        _audio.PlayPvs(tool.Comp.RepairSound, seal);
        _charges.UseCharges(tool, settings.SealCost);
        args.Handled = true;
    }
}
