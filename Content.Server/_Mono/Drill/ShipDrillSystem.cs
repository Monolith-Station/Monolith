using System.Numerics;
using Content.Server.Gatherable;
using Content.Server.Power.EntitySystems;
using Content.Shared.Whitelist;
using Robust.Server.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.Drill;

public partial class ShipDrillSystem : EntitySystem
{

    [Dependency] private EntityLookupSystem _look = default!;
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private ITileDefinitionManager _tileDef = default!;
    [Dependency] private GatherableSystem _gather = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;

    private List<Entity<MapGridComponent>> _grids = new();
    private HashSet<EntityUid> _ents = new();
    private HashSet<Vector2i> _nonEmptyTiles = new();
    private List<(Vector2i GridIndices, Tile Tile)> _tileChanges = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SalvageableGridComponent, GridSplitEvent>(OnSalvageableGridSplit);
    }

    private void OnSalvageableGridSplit(EntityUid uid, SalvageableGridComponent component, ref GridSplitEvent args)
    {
        foreach (var grid in args.NewGrids)
            EnsureComp<SalvageableGridComponent>(grid);
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<ShipDrillComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var comp, out var xform))
        {
            comp.Cooldown -= frameTime;
            if (comp.Cooldown > 0f)
                continue;

            comp.Cooldown = MathF.Max(0f, comp.Cooldown + comp.Interval);
            if (!xform.Anchored || xform.GridUid is not { } dGrid || !this.IsPowered(uid, EntityManager))
                continue;

            var coords = _xform.GetMapCoordinates(uid, xform);
            var angle = _xform.GetWorldRotation(xform);

            var dVec = comp.DrillSize / 2;
            var tVec = new Vector2(0.25f, 0.25f);

            var worldBox = new Box2Rotated(
                new Box2(coords.Offset(-dVec + comp.DrillOffsets).Position, coords.Offset(dVec + comp.DrillOffsets).Position),
                angle,
                coords.Position);

            // I dont want to do this but RT lookups being so evil is fucking insane.
            // Apparently tile lookup is bigger than entity lookup for literally 0 reason.

            var tileWorldBox = new Box2Rotated(
                new Box2(coords.Offset(-dVec + tVec + comp.DrillOffsets).Position, coords.Offset(dVec - tVec + comp.DrillOffsets).Position),
                angle,
                coords.Position);

            _grids.Clear();
            _map.FindGridsIntersecting(coords.MapId, worldBox, ref _grids);

            foreach (var grid in _grids)
            {
                if (grid.Owner == dGrid || _whitelist.IsWhitelistFail(comp.GridWhitelist, grid.Owner))
                    continue;

                _look.GetEntitiesIntersecting(grid.Owner, worldBox, _ents, LookupFlags.StaticSundries);
                foreach (var ent in _ents)
                {
                    if (!TryComp<TransformComponent>(ent, out var target) || !target.Anchored || target.ParentUid != grid.Owner)
                        continue;

                    _nonEmptyTiles.Add(_map.CoordinatesToTile(grid.Owner, grid, target.Coordinates));
                    comp.DrillType?.Drill(ent, uid, this, EntityManager);
                }

                foreach (var tileRef in _map.GetTilesIntersecting(grid.Owner, grid, tileWorldBox))
                {
                    if (_nonEmptyTiles.Contains(tileRef.GridIndices))
                        continue;

                    if (comp.TileWhitelist != null && !comp.TileWhitelist.Contains(_tileDef[tileRef.Tile.TypeId].ID))
                        continue;

                    _tileChanges.Add((tileRef.GridIndices, Tile.Empty));
                }

                _map.SetTiles(grid, _tileChanges);
                _tileChanges.Clear();

                _ents.Clear();
                _nonEmptyTiles.Clear();
            }
        }
    }
}
