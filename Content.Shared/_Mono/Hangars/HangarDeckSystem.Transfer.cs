using System.Numerics;
using Content.Shared.Item;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Shared._Mono.Hangars;

public abstract partial class HangarDeckSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    private List<Entity<MapGridComponent>> _passingShips = new();
    private HashSet<EntityUid> _deckObjects = new();
    private Dictionary<EntityUid, int> _firstDeck = new();
    private List<(EntityUid Deck, int Next)> _deckLinks = new();

    private void IndexDeck(EntityUid key, EntityUid deck)
    {
        var next = _firstDeck.GetValueOrDefault(key, -1);
        _firstDeck[key] = _deckLinks.Count;
        _deckLinks.Add((deck, next));
    }

    public bool TryGetDeckBelow(TransformComponent transform, out EntityUid deck, out Vector2i tile)
    {
        deck = default;
        tile = default;
        if ((transform.GridUid ?? transform.MapUid) is not { } key || !_firstDeck.TryGetValue(key, out var link))
            return false;

        var world = _transform.GetWorldPosition(transform);
        while (link >= 0)
        {
            (deck, link) = _deckLinks[link];
            if (!TryComp<HangarDeckComponent>(deck, out var hangar) || hangar.Index is not { } index ||
                !TryComp<MapGridComponent>(deck, out var grid) || Transform(deck).MapUid != transform.MapUid)
                continue;

            tile = _maps.WorldToTile(deck, grid, world);
            if (index.Tiles.Contains(tile))
                return true;
        }
        return false;
    }

    private void CollectDeckObjects(EntityUid hangar, MapGridComponent grid, HangarDeckComponent.DeckIndex index, Box2 bounds)
    {
        var xform = Transform(hangar);
        if (xform.MapUid is { } map)
            IndexDeck(map, hangar);
        var (_, _, world, inverse) = _transform.GetWorldPositionRotationMatrixWithInv(xform);
        _passingShips.Clear();
        _maps.FindGridsIntersecting(xform.MapID, world.TransformBox(bounds), ref _passingShips,
            approx: true, includeMap: false);
        if (_passingShips.Count < 2 || !_tiles.TryGetDefinition(DeckTileId, out var deck))
            return;

        foreach (var ship in _passingShips)
        {
            if (ship.Owner == hangar || TerminatingOrDeleted(ship.Owner))
                continue;

            var shipToDeck = _transform.GetWorldMatrix(ship.Owner) * inverse;
            var overlap = bounds.Intersect(shipToDeck.TransformBox(ship.Comp.LocalAABB));
            if (overlap.IsEmpty())
                continue;

            IndexDeck(ship.Owner, hangar);
            _deckObjects.Clear();
            _lookup.GetLocalEntitiesIntersecting(hangar, overlap, _deckObjects,
                LookupFlags.Dynamic | LookupFlags.Sundries | LookupFlags.Approximate);
            foreach (var uid in _deckObjects)
            {
                if (TerminatingOrDeleted(uid))
                    continue;

                var item = Transform(uid);
                if (item.ParentUid != hangar || item.Anchored || !item.GridTraversal ||
                    !TryComp<PhysicsComponent>(uid, out var body) || body.BodyType == BodyType.Static ||
                    body.BodyStatus != BodyStatus.OnGround || (!body.CanCollide && !HasComp<ItemComponent>(uid)) ||
                    !index.Tiles.Contains(_maps.TileIndicesFor(hangar, grid, item.Coordinates)) ||
                    !HasShipFloor(ship, Vector2.Transform(item.LocalPosition, world), deck.TileId))
                    continue;

                var linear = body.LinearVelocity;
                var angular = body.AngularVelocity;
                AttachToShip(uid, item, ship.Owner);
                if (item.ParentUid != ship.Owner || TerminatingOrDeleted(uid))
                    continue;

                _physics.SetLinearVelocity(uid, linear, body: body);
                _physics.SetAngularVelocity(uid, angular, body: body);
            }
        }
    }
}
