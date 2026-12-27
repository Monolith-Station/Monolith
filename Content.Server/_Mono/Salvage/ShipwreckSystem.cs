using System.Linq;
using Content.Server.Decals;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.Station.Components;
using Content.Server.Storage.EntitySystems;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Decals;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Content.Shared.Random.Helpers;
using Content.Shared.Shuttles.Components;
using Content.Shared.Tag;
using Content.Shared.Whitelist;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.Server._Mono.Salvage;

public sealed class ShipwreckSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private ShuttleSystem _shuttles = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Dependency] private TagSystem _tags = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private DecalSystem _decals = default!;
    [Dependency] private EntityStorageSystem _storage = default!;

    private enum Damage : byte
    {
        None,
        Scorched,
        Plating,
        Lattice,
        Breach,
        Rock,
    }

    public Dictionary<VesselPrototype, float> GetCandidates(ShipwreckPrototype config)
    {
        var candidates = new Dictionary<VesselPrototype, float>();
        var paths = new HashSet<ResPath>();
        var groups = _prototypes.EnumeratePrototypes<VesselPrototype>()
            .Where(v => v.LimitActive != 0 && (config.CivilianYards.Contains(v.Group) || config.FactionLoot.ContainsKey(v.Group)))
            .Where(v => paths.Add(v.ShuttlePath))
            .GroupBy(v => Tier(config, v));

        foreach (var group in groups)
        {
            if (!config.Weights.TryGetValue(group.Key, out var weight) || weight <= 0)
                continue;

            var perHull = weight / group.Count();
            foreach (var vessel in group)
                candidates.Add(vessel, perHull);
        }

        return candidates;
    }

    private static WreckTier Tier(ShipwreckPrototype config, VesselPrototype vessel)
    {
        if (config.CapitalClasses.Overlaps(vessel.Classes) || vessel.RequireCrew ||
            vessel.Category == VesselSize.Large && vessel.LimitActive > 0)
            return WreckTier.Capital;

        return config.FactionLoot.ContainsKey(vessel.Group) || config.MilitaryClasses.Overlaps(vessel.Classes)
            ? WreckTier.Military
            : WreckTier.Civilian;
    }

    public bool TrySpawn(ShipwreckPrototype config, Dictionary<VesselPrototype, float> candidates,
        EntityCoordinates target, out EntityUid spawned)
    {
        spawned = EntityUid.Invalid;
        while (_random.TryPickAndTake(candidates, out var vessel))
        {
            if (!_loader.TryLoadGrid(vessel.ShuttlePath, out var map, out var grid))
            {
                Log.Warning($"Failed to load wreck hull {vessel.ID}");
                continue;
            }

            try
            {
                var uid = grid.Value.Owner;
                if (!HasComp<ShuttleComponent>(uid) || !_map.GetAllTiles(uid, grid.Value.Comp).MoveNext())
                    continue;

                RemComp<BecomesStationComponent>(uid);
                RemComp<ShipGridLockComponent>(uid);
                RemComp<GridFillComponent>(uid);
                var damage = PlanDamage(config, grid.Value);
                StripShip(config, grid.Value, damage);
                ApplyDamage(config, grid.Value, damage);
                _map.InitializeMap(map.Value.Owner);
                if (!Populate(config, vessel, grid.Value))
                    continue;

                if (!_shuttles.TryFTLProximity(uid, target))
                    return false;

                spawned = uid;
                return true;
            }
            finally
            {
                Del(map.Value.Owner);
            }
        }

        Log.Warning($"No usable shipyard hulls left for {config.ID}");
        return false;
    }

    private Dictionary<Vector2i, Damage> PlanDamage(ShipwreckPrototype config, Entity<MapGridComponent> grid)
    {
        var hull = new HashSet<Vector2i>();
        var tiles = new List<Vector2i>();
        foreach (var tile in _map.GetAllTiles(grid, grid.Comp))
        {
            hull.Add(tile.GridIndices);
            tiles.Add(tile.GridIndices);
        }

        var damage = new Dictionary<Vector2i, Damage>();
        var edge = tiles.FindAll(p => !IsInterior(hull, p));
        var impacts = 1 + tiles.Count / config.TilesPerImpact;
        for (var i = 0; i < impacts; i++)
        {
            var center = _random.Pick(i == 0 ? edge : tiles);
            var radius = config.ImpactRadius * _random.NextFloat(0.7f, 1.2f);
            foreach (var (pos, distance) in Blast(center, radius))
            {
                if (!hull.Contains(pos))
                    continue;

                var severity = distance switch
                {
                    < 0.36f => Damage.Breach,
                    < 0.55f => Damage.Lattice,
                    < 0.8f => Damage.Plating,
                    _ => Damage.Scorched,
                };
                if (severity > damage.GetValueOrDefault(pos))
                    damage[pos] = severity;
            }
        }

        if (_random.Prob(config.RockChance))
        {
            edge.RemoveAll(damage.ContainsKey);
            if (edge.Count > 0)
            {
                foreach (var (pos, _) in Blast(_random.Pick(edge), config.RockRadius))
                {
                    hull.Add(pos);
                    damage[pos] = Damage.Rock;
                }
            }
        }

        foreach (var (pos, severity) in damage)
        {
            if (severity == Damage.Breach)
                hull.Remove(pos);
        }

        RemoveFragments(hull, damage);
        return damage;
    }

    private static bool IsInterior(HashSet<Vector2i> hull, Vector2i pos)
    {
        return hull.Contains(pos + Vector2i.Left) && hull.Contains(pos + Vector2i.Right) &&
               hull.Contains(pos + Vector2i.Up) && hull.Contains(pos + Vector2i.Down);
    }

    private IEnumerable<(Vector2i Position, float Distance)> Blast(Vector2i center, float radius)
    {
        var size = (int) MathF.Ceiling(radius);
        for (var x = -size; x <= size; x++)
        for (var y = -size; y <= size; y++)
        {
            var distance = (MathF.Sqrt(x * x + y * y) + _random.NextFloat(-0.55f, 0.55f)) / radius;
            if (distance < 1)
                yield return (center + new Vector2i(x, y), distance);
        }
    }

    private static void RemoveFragments(HashSet<Vector2i> remaining, Dictionary<Vector2i, Damage> damage)
    {
        var largest = new List<Vector2i>();
        var part = new List<Vector2i>();
        while (remaining.Count > 0)
        {
            Visit(remaining.First());
            for (var i = 0; i < part.Count; i++)
            {
                var p = part[i];
                Visit(p + Vector2i.Left);
                Visit(p + Vector2i.Right);
                Visit(p + Vector2i.Up);
                Visit(p + Vector2i.Down);
            }

            if (part.Count > largest.Count)
                (part, largest) = (largest, part);
            foreach (var pos in part)
                damage[pos] = Damage.Breach;
            part.Clear();
        }

        void Visit(Vector2i pos)
        {
            if (remaining.Remove(pos))
                part.Add(pos);
        }
    }

    private void StripShip(ShipwreckPrototype config, Entity<MapGridComponent> grid, Dictionary<Vector2i, Damage> damage)
    {
        var remove = new List<EntityUid>();
        var replacements = new Dictionary<Vector2i, (EntProtoId Id, Angle Rotation)>();
        var children = Transform(grid).ChildEnumerator;
        while (children.MoveNext(out var uid))
        {
            var pos = _map.LocalToTile(grid, grid.Comp, Transform(uid).Coordinates);
            var severity = damage.GetValueOrDefault(pos);
            if (severity >= Damage.Lattice || _whitelist.IsValid(config.Strip, uid))
                remove.Add(uid);
            else if (_tags.HasTag(uid, "Wall"))
            {
                if (severity >= Damage.Plating || _random.Prob(config.WallDamageChance))
                {
                    remove.Add(uid);
                    if (_random.Prob(config.GirderChance))
                        replacements[pos] = ("Girder", Angle.Zero);
                }
                else if (severity == Damage.Scorched && _random.Prob(config.RustChance))
                {
                    remove.Add(uid);
                    replacements[pos] = ("WallReinforcedRust", Angle.Zero);
                }
            }
            else if (_whitelist.IsValid(config.Computers, uid))
            {
                remove.Add(uid);
                replacements[pos] = ("ComputerBroken", Transform(uid).LocalRotation);
            }
            else if (_whitelist.IsValid(config.Disable, uid))
            {
                remove.Add(uid);
                if (MetaData(uid).EntityPrototype is { } proto &&
                    _prototypes.EnumerateParents(proto, true).FirstOrDefault(p => config.Wreckage.ContainsKey(p.ID)) is { } match)
                    replacements[pos] = (config.Wreckage[match.ID], Transform(uid).LocalRotation);
                else if (_random.Prob(config.FrameChance))
                    replacements[pos] = ("MachineFrameDestroyed", Transform(uid).LocalRotation);
            }
            else if (_whitelist.IsValid(config.Fragile, uid) &&
                     (severity >= Damage.Plating || _random.Prob(config.FragileDamageChance)))
                remove.Add(uid);
        }

        foreach (var uid in remove)
            Del(uid);
        foreach (var (pos, replacement) in replacements)
            SpawnAttachedTo(replacement.Id, _map.GridTileToLocal(grid, grid.Comp, pos), rotation: replacement.Rotation);
    }

    private void ApplyDamage(ShipwreckPrototype config, Entity<MapGridComponent> grid, Dictionary<Vector2i, Damage> damage)
    {
        var plating = _prototypes.Index<ContentTileDefinition>("PlatingDamaged");
        var lattice = new Tile(_prototypes.Index<ContentTileDefinition>("Lattice").TileId);
        var rock = _prototypes.Index<ContentTileDefinition>("FloorAsteroidSand");
        var changes = new List<(Vector2i, Tile)>(damage.Count);
        foreach (var (pos, severity) in damage)
        {
            if (severity == Damage.Rock)
                changes.Add((pos, _tiles.GetVariantTile(rock, _random)));
        }

        foreach (var (pos, severity) in damage)
        {
            if (severity == Damage.Breach)
                changes.Add((pos, Tile.Empty));
            else if (severity == Damage.Lattice)
                changes.Add((pos, lattice));
            else if (severity == Damage.Plating)
                changes.Add((pos, _tiles.GetVariantTile(plating, _random)));
        }

        _map.SetTiles(grid, grid.Comp, changes);
        EnsureComp<DecalGridComponent>(grid);
        foreach (var tile in _map.GetAllTiles(grid, grid.Comp))
        {
            var pos = tile.GridIndices;
            var severity = damage.GetValueOrDefault(pos);
            if (severity == Damage.Rock)
                Spawn(_random.Pick(config.Rocks), _map.GridTileToLocal(grid, grid.Comp, pos));
            else if (severity != Damage.Lattice && (severity != Damage.None || _random.Prob(config.GrimeChance)))
            {
                var decal = _random.Pick(severity == Damage.None ? config.Grime : config.Scars);
                _decals.TryAddDecal(decal, new EntityCoordinates(grid, pos), out _, cleanable: true);
            }
        }
    }

    private bool Populate(ShipwreckPrototype config, VesselPrototype vessel, Entity<MapGridComponent> grid)
    {
        var open = new List<Vector2i>();
        var bodies = GetEntityQuery<PhysicsComponent>();
        var lattice = _prototypes.Index<ContentTileDefinition>("Lattice").TileId;
        var floor = new HashSet<Vector2i>();
        foreach (var tile in _map.GetAllTiles(grid, grid.Comp))
        {
            if (tile.Tile.TypeId == lattice)
                continue;
            floor.Add(tile.GridIndices);

            var blocked = false;
            foreach (var uid in _map.GetAnchoredEntities(grid, tile.GridIndices))
            {
                if (!bodies.TryComp(uid, out var body) || !body.Hard || (body.CollisionLayer & (int) CollisionGroup.MobMask) == 0)
                    continue;
                blocked = true;
                break;
            }

            if (!blocked)
                open.Add(tile.GridIndices);
        }

        if (open.Count == 0)
            return false;

        _random.Shuffle(open);
        var interior = open.FindLastIndex(p => IsInterior(floor, p));
        if (interior >= 0)
            (open[interior], open[^1]) = (open[^1], open[interior]);
        var crate = Spawn("CrateGenericSteel", NextSpot());
        var valuables = new List<EntProtoId>(config.Valuables);
        var rolls = Tier(config, vessel) == WreckTier.Capital ? config.CapitalCacheRolls : config.CacheRolls;
        for (var i = 0; i < rolls && valuables.Count > 0; i++)
            AddLoot(_random.PickAndTake(valuables));
        if (config.FactionLoot.TryGetValue(vessel.Group, out var loot))
            AddLoot(_random.Pick(loot));

        var infestation = _random.Pick(config.Infestations);
        var mobs = Math.Min(config.MaxMobs, config.MinMobs + floor.Count / config.TilesPerMob);
        for (var i = 0; i < mobs && open.Count > 0; i++)
            Spawn(_random.Pick(infestation), NextSpot());

        var salvage = Math.Min(config.MaxSalvage, 1 + floor.Count / config.TilesPerSalvage);
        for (var i = 0; i < salvage && open.Count > 0; i++)
            Spawn(_random.Pick(config.Salvage), NextSpot());

        foreach (var tile in open)
        {
            if (_random.Prob(config.DebrisChance))
                Spawn(_random.Pick(config.Debris), _map.GridTileToLocal(grid, grid.Comp, tile));
        }
        return true;

        EntityCoordinates NextSpot()
        {
            var pos = open[^1];
            open.RemoveAt(open.Count - 1);
            return _map.GridTileToLocal(grid, grid.Comp, pos);
        }

        void AddLoot(EntProtoId id)
        {
            _storage.Insert(Spawn(id, Transform(crate).Coordinates), crate);
        }
    }
}
