using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;
using PhysicsTransform = Robust.Shared.Physics.Transform;

namespace Content.Shared._Mono.Hangars;

public sealed partial class HangarDeckSystem : EntitySystem
{
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IGameTiming _timing = default!;

    public const string DeckTileId = "FloorHangarDeck";
    private HashSet<EntityUid> _refreshContacts = new();
    private HashSet<EntityUid> _refreshingContacts = new();
    private List<string> _removedFixtures = new();
    private List<Entity<MapGridComponent>> _nearbyGrids = new();

    public override void Initialize()
    {
        UpdatesBefore.Add(typeof(SharedPhysicsSystem));
        InitializeObstacles();
        _transform.OnGlobalMoveEvent += OnMove;
        SubscribeLocalEvent<PhysicsUpdateBeforeSolveEvent>(BeforeSolve);
        SubscribeLocalEvent<HangarDeckComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<HangarDeckComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<HangarDeckComponent, TileChangedEvent>(OnTilesChanged);
        SubscribeLocalEvent<HangarDeckComponent, GridFixtureChangeEvent>(OnFixturesChanged);
        SubscribeLocalEvent<HangarDeckComponent, PreventCollideEvent>(OnPreventCollide);
        if (_net.IsServer)
        {
            SubscribeLocalEvent<TileChangedEvent>(OnUnmarkedGridTilesChanged);
            SubscribeLocalEvent<PhysicsUpdateAfterSolveEvent>(AfterSolve);
        }
    }

    public override void Shutdown()
    {
        _transform.OnGlobalMoveEvent -= OnMove;
        base.Shutdown();
    }

    private void OnMove(ref MoveEvent args)
    {
        var xform = args.Component;
        var hangar = args.NewPosition.EntityId;
        if (xform.GridUid != hangar || !xform.GridTraversal || xform.Anchored || xform.ParentUid != hangar ||
            args.OnlyRotation || _timing.ApplyingState || !HasComp<HangarDeckComponent>(hangar) ||
            !TryComp<MapGridComponent>(hangar, out var deckGrid) ||
            !_tiles.TryGetDefinition(DeckTileId, out var deck) ||
            _maps.GetTileRef(hangar, deckGrid, args.NewPosition).Tile.TypeId != deck.TileId)
            return;

        var world = _transform.GetWorldPosition(xform);
        var ship = args.OldPosition.EntityId;
        if (ship == hangar || !TryComp<MapGridComponent>(ship, out var shipGrid) ||
            Transform(ship).MapUid != xform.MapUid || !HasShipFloor((ship, shipGrid), world, deck.TileId))
        {
            _nearbyGrids.Clear();
            _maps.FindGridsIntersecting(xform.MapID, Box2.CenteredAround(world, Vector2.One),
                ref _nearbyGrids, approx: true, includeMap: false);
            ship = EntityUid.Invalid;
            foreach (var candidate in _nearbyGrids)
            {
                if (candidate.Owner == hangar || !HasShipFloor(candidate, world, deck.TileId))
                    continue;

                ship = candidate.Owner;
                break;
            }

            if (ship == EntityUid.Invalid)
                return;
        }

        AttachToShip(args.Sender, xform, ship);
    }

    private void AttachToShip(EntityUid uid, TransformComponent xform, EntityUid ship)
    {
        xform.GridTraversal = false;
        try
        {
            _transform.SetParent(uid, xform, ship);
        }
        finally
        {
            xform.GridTraversal = true;
        }
    }

    private bool HasShipFloor(Entity<MapGridComponent> grid, Vector2 world, ushort deck)
    {
        return !TerminatingOrDeleted(grid.Owner) &&
               _maps.TryGetTileRef(grid.Owner, grid.Comp, world, out var floor) &&
               !floor.Tile.IsEmpty && floor.Tile.TypeId != deck;
    }

    private void OnUnmarkedGridTilesChanged(ref TileChangedEvent args)
    {
        var uid = args.Entity.Owner;
        if (HasComp<HangarDeckComponent>(uid) || TerminatingOrDeleted(uid) ||
            !_tiles.TryGetDefinition(DeckTileId, out var definition))
            return;

        foreach (var change in args.Changes)
        {
            if (change.NewTile.TypeId != definition.TileId)
                continue;

            EnsureComp<HangarDeckComponent>(uid);
            break;
        }
    }

    private void OnStartup(Entity<HangarDeckComponent> ent, ref ComponentStartup args)
    {
        ent.Comp.NeedsFullScan = true;
        _refreshContacts.Add(ent.Owner);
    }

    private void OnShutdown(Entity<HangarDeckComponent> ent, ref ComponentShutdown args)
    {
        if (!TerminatingOrDeleted(ent.Owner))
            _refreshContacts.Add(ent.Owner);
    }

    private void OnTilesChanged(Entity<HangarDeckComponent> ent, ref TileChangedEvent args)
    {
        if (!_tiles.TryGetDefinition(DeckTileId, out var deck))
            return;

        foreach (var change in args.Changes)
        {
            var wasDeck = change.OldTile.TypeId == deck.TileId;
            var isDeck = change.NewTile.TypeId == deck.TileId;
            if (wasDeck == isDeck)
                continue;

            if (wasDeck)
            {
                if (_net.IsServer && ent.Comp.BlockedTiles.Remove(change.GridIndices))
                    Dirty(ent);
                ent.Comp.NeedsPrune = true;
                if (change.NewTile.IsEmpty)
                    continue;

                var tile = change.GridIndices;
                var cell = new Box2i(tile, tile + Vector2i.One);
                ent.Comp.DirtyBounds = ent.Comp.DirtyBounds?.Union(cell) ?? cell;
                _refreshContacts.Add(ent.Owner);
            }
            else if (!change.OldTile.IsEmpty && !ent.Comp.NeedsFullScan)
            {
                ent.Comp.NeedsFullScan = true;
                ent.Comp.PendingFixtures.Clear();
                _refreshContacts.Add(ent.Owner);
            }
        }
    }

    private void OnFixturesChanged(EntityUid uid, HangarDeckComponent deck, GridFixtureChangeEvent args)
    {
        if (deck.NeedsFullScan)
            return;

        deck.NeedsPrune = true;
        deck.PendingFixtures.UnionWith(args.NewFixtures.Keys);
    }

    public override void Update(float frameTime)
    {
        if (_refreshContacts.Count == 0)
            return;

        (_refreshContacts, _refreshingContacts) = (_refreshingContacts, _refreshContacts);
        foreach (var uid in _refreshingContacts)
        {
            if (TryComp<PhysicsComponent>(uid, out var body) && body.CanCollide)
                _physics.RegenerateContacts((uid, body));
        }

        _refreshingContacts.Clear();
    }

    private void BeforeSolve(ref PhysicsUpdateBeforeSolveEvent args)
    {
        _stepTime = args.DeltaTime;
        var grids = EntityQueryEnumerator<HangarDeckComponent, MapGridComponent>();
        while (grids.MoveNext(out var uid, out var deck, out var grid))
        {
            if (deck.NeedsFullScan || deck.NeedsPrune)
                UpdateCache((uid, grid), deck);

            if (_net.IsServer && deck.DeckBounds is { } bounds)
                CollectDeckObjects(uid, grid, (Box2) bounds);

            foreach (var fixture in deck.Split.Keys)
            {
                foreach (var other in fixture.Contacts.Keys)
                {
                    _checkContacts.Add((uid, deck, fixture, other));
                }
            }
        }

        foreach (var (uid, deck, fixture, other) in _checkContacts)
        {
            if (fixture.Contacts.TryGetValue(other, out var contact) && !contact.Deleting &&
                HasComp<MapGridComponent>(other.Owner) &&
                (deck.PassableFixtures.Contains(fixture) || SkipGridContact(uid, deck, fixture, other, false)))
                _physics.DestroyContact(contact);
        }
        _checkContacts.Clear();
    }

    private void OnPreventCollide(Entity<HangarDeckComponent> ent, ref PreventCollideEvent args)
    {
        if (args.Cancelled || !HasComp<MapGridComponent>(args.OtherEntity))
            return;

        if ((ent.Comp.NeedsFullScan || ent.Comp.NeedsPrune) && TryComp<MapGridComponent>(ent.Owner, out var grid))
            UpdateCache((ent.Owner, grid), ent.Comp);

        if (ent.Comp.PassableFixtures.Contains(args.OurFixture) ||
            SkipGridContact(ent.Owner, ent.Comp, args.OurFixture, args.OtherFixture, _net.IsServer))
            args.Cancelled = true;
    }

    private void UpdateCache(Entity<MapGridComponent> grid, HangarDeckComponent deck)
    {
        if (grid.Comp.TileSize == 1 && _tiles.TryGetDefinition(DeckTileId, out var definition) &&
            TryComp<FixturesComponent>(grid.Owner, out var fixtures))
        {
            if (deck.NeedsFullScan)
            {
                ClearCache(deck);
                foreach (var (id, fixture) in fixtures.Fixtures)
                {
                    ClassifyFixture(grid, deck, id, fixture, definition.TileId);
                }
            }
            else
            {
                foreach (var (id, (fixture, area)) in deck.DeckFixtures)
                {
                    if (fixtures.Fixtures.TryGetValue(id, out var current))
                    {
                        if (ReferenceEquals(fixture, current) &&
                            (deck.DirtyBounds is not { } dirty || !dirty.Intersects(area)))
                            continue;

                        deck.PendingFixtures.Add(id);
                    }

                    deck.Split.Remove(fixture);
                    deck.PassableFixtures.Remove(fixture);
                    _removedFixtures.Add(id);
                }

                foreach (var id in _removedFixtures)
                {
                    deck.DeckFixtures.Remove(id);
                }

                _removedFixtures.Clear();
                foreach (var id in deck.PendingFixtures)
                {
                    if (!deck.DeckFixtures.ContainsKey(id) && fixtures.Fixtures.TryGetValue(id, out var fixture))
                        ClassifyFixture(grid, deck, id, fixture, definition.TileId);
                }
            }
        }
        else
        {
            ClearCache(deck);
        }

        deck.DeckBounds = null;
        if (_net.IsServer)
        {
            foreach (var (_, area) in deck.DeckFixtures.Values)
            {
                deck.DeckBounds = deck.DeckBounds?.Union(area) ?? area;
            }
        }

        deck.PendingFixtures.Clear();
        deck.NeedsFullScan = false;
        deck.NeedsPrune = false;
        deck.DirtyBounds = null;
    }

    private static void ClearCache(HangarDeckComponent deck)
    {
        deck.Split.Clear();
        deck.DeckFixtures.Clear();
        deck.PassableFixtures.Clear();
    }

    private void ClassifyFixture(Entity<MapGridComponent> grid, HangarDeckComponent deck, string id, Fixture fixture, ushort tile)
    {
        if (!id.StartsWith("grid_chunk-", StringComparison.Ordinal) || fixture.Shape is not PolygonShape { VertexCount: 4 } shape)
            return;

        var bounds = shape.ComputeAABB(PhysicsTransform.Empty, 0).Enlarged(-shape.Radius);
        var area = new Box2i((int) MathF.Round(bounds.Left), (int) MathF.Round(bounds.Bottom),
            (int) MathF.Round(bounds.Right), (int) MathF.Round(bounds.Top));
        if (area.Left >= area.Right || area.Bottom >= area.Top)
            return;

        Box2i? solid = null;
        var solidCount = 0;
        var hasDeck = false;
        for (var y = area.Bottom; y < area.Top; y++)
        {
            for (var x = area.Left; x < area.Right; x++)
            {
                var index = new Vector2i(x, y);
                if (_maps.GetTileRef(grid, index).Tile.TypeId == tile)
                {
                    hasDeck = true;
                    var blocked = HasSolidAnchor(grid, index);
                    if (_net.IsServer && (blocked ? deck.BlockedTiles.Add(index) : deck.BlockedTiles.Remove(index)))
                        Dirty(grid.Owner, deck);
                    if (!blocked)
                        continue;
                }

                var cell = new Box2i(x, y, x + 1, y + 1);
                solid = solid?.Union(cell) ?? cell;
                solidCount++;
            }
        }

        if (!hasDeck)
            return;

        deck.DeckFixtures.Add(id, (fixture, area));
        if (solid is not { } hull)
        {
            deck.PassableFixtures.Add(fixture);
            foreach (var other in fixture.Contacts.Keys)
            {
                _checkContacts.Add((grid.Owner, deck, fixture, other));
            }
            return;
        }

        deck.Split.Add(fixture, solidCount == hull.Area ? new List<Box2>(1) { (Box2) hull } : GetSolidRuns(grid, hull, tile));
    }
}
