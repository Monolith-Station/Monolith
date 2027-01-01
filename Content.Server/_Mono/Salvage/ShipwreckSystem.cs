using System.Linq;
using System.Numerics;
using Content.Server._Mono.ShipRepair;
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

public sealed partial class ShipwreckSystem : EntitySystem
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
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private ShipRepairSystem _repair = default!;

    private enum Damage : byte
    {
        None,
        Scorched,
        Plating,
        Lattice,
        Breach,
        Sand,
        Rock,
    }

    public List<Vector2> GetWreckPositions(float min, float max, int count)
    {
        var positions = new List<Vector2>(count);
        var start = _random.NextAngle();
        for (var i = 0; i < count; i++)
        {
            var distance = MathHelper.Lerp(min, max, (i + _random.NextFloat()) / count);
            var bearing = start + Angle.FromDegrees(360 * (i + _random.NextFloat()) / count);
            positions.Add(bearing.RotateVec(new Vector2(distance, 0)));
        }
        _random.Shuffle(positions);
        return positions;
    }

    public Dictionary<VesselPrototype, float> GetCandidates(ShipwreckPrototype config)
    {
        var candidates = new Dictionary<VesselPrototype, float>();
        var paths = new HashSet<ResPath>();
        var groups = _prototypes.EnumeratePrototypes<VesselPrototype>()
            .Where(v => v.LimitActive != 0 && (config.CivilianYards.Contains(v.Group) || config.MilitaryYards.Contains(v.Group)))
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

        return config.MilitaryYards.Contains(vessel.Group) || config.MilitaryClasses.Overlaps(vessel.Classes)
            ? WreckTier.Military
            : WreckTier.Civilian;
    }

    public bool TrySpawn(ShipwreckPrototype config, Dictionary<VesselPrototype, float> candidates,
        EntityCoordinates target, out EntityUid spawned)
    {
        spawned = EntityUid.Invalid;
        var distance = _transform.ToMapCoordinates(target).Position.Length();
        var region = config.Regions.Where(r => r.MinDistance <= distance).MaxBy(r => r.MinDistance);
        if (region == null)
            return false;

        var pristine = _random.Prob(region.PristineChance);
        while (candidates.Count > 0)
        {
            var survey = pristine ? null : PlanSurvey(config, candidates, region, distance);
            var vessel = survey?.Hull ?? _random.Pick(candidates);
            candidates.Remove(vessel);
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
                var destruction = pristine ? 0f : Math.Clamp(region.Destruction.Next(_random) / 100f, 0f, 1f);
                var damage = pristine ? new Dictionary<Vector2i, Damage>() : PlanDamage(config, grid.Value, destruction);
                var occupied = new HashSet<Vector2i>();
                var console = StripShip(config, grid.Value, damage, occupied, destruction, region.BreakHelm);
                if (!pristine)
                    ApplyDamage(config, grid.Value, damage, destruction);
                _map.InitializeMap(map.Value.Owner);
                if (!Populate(config, vessel, grid.Value, occupied, console, destruction, survey))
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

    private Dictionary<Vector2i, Damage> PlanDamage(ShipwreckPrototype config, Entity<MapGridComponent> grid, float destruction)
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
        var impacts = 1 + (int) (tiles.Count * destruction / config.TilesPerImpact);
        var impactRadius = MathHelper.Lerp(config.MinImpactRadius, config.MaxImpactRadius, destruction);
        for (var i = 0; i < impacts; i++)
        {
            var center = _random.Pick(i == 0 ? edge : tiles);
            var radius = impactRadius * _random.NextFloat(0.7f, 1.2f);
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

        if (_random.Prob(config.RockChance * destruction))
        {
            edge.RemoveAll(damage.ContainsKey);
            if (edge.Count > 0)
            {
                var center = _random.Pick(edge);
                var deposit = GrowDeposit(center, config.RockTiles.Next(_random));
                foreach (var pos in deposit)
                {
                    hull.Add(pos);
                    damage[pos] = pos == center || IsInterior(deposit, pos) || _random.Prob(config.RockEdgeChance)
                        ? Damage.Rock
                        : Damage.Sand;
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

    private HashSet<Vector2i> GrowDeposit(Vector2i start, int size)
    {
        var deposit = new HashSet<Vector2i>();
        var frontier = new List<Vector2i> { start };
        while (deposit.Count < size)
        {
            var pos = _random.PickAndTake(frontier);
            if (!deposit.Add(pos))
                continue;

            frontier.Add(pos + Vector2i.Left);
            frontier.Add(pos + Vector2i.Right);
            frontier.Add(pos + Vector2i.Up);
            frontier.Add(pos + Vector2i.Down);
        }

        return deposit;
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

    private EntityUid? StripShip(ShipwreckPrototype config, Entity<MapGridComponent> grid,
        Dictionary<Vector2i, Damage> damage, HashSet<Vector2i> occupied, float destruction, bool breakHelm)
    {
        EntityUid? console = null;
        var strip = new List<EntityUid>();
        var remove = new List<EntityUid>();
        var replacements = new Dictionary<Vector2i, (EntProtoId Id, Angle Rotation, Box2? Bounds)>();
        var children = Transform(grid).ChildEnumerator;
        while (children.MoveNext(out var uid))
        {
            if (_whitelist.IsValid(config.Strip, uid))
            {
                strip.Add(uid);
                continue;
            }

            var xform = Transform(uid);
            var pos = _map.LocalToTile(grid, grid.Comp, xform.Coordinates);
            var severity = damage.GetValueOrDefault(pos);
            Box2? bounds = null;
            if (HasComp<ThrusterComponent>(uid))
            {
                bounds = _lookup.GetAABBNoContainer(uid, xform.LocalPosition, xform.LocalRotation);
                foreach (var tile in _map.GetLocalTilesIntersecting(grid, grid.Comp, bounds.Value, ignoreEmpty: false))
                {
                    var hit = tile.Tile.IsEmpty ? Damage.Breach : damage.GetValueOrDefault(tile.GridIndices);
                    if (hit > severity)
                        severity = hit;
                }
            }

            if (severity >= Damage.Lattice)
                remove.Add(uid);
            else if (_tags.HasTag(uid, "Wall"))
            {
                if (severity >= Damage.Plating || _random.Prob(config.WallDamageChance * destruction))
                {
                    remove.Add(uid);
                    if (_random.Prob(config.GirderChance))
                        replacements[pos] = ("Girder", Angle.Zero, null);
                }
                else if (severity == Damage.Scorched && _random.Prob(config.RustChance))
                {
                    remove.Add(uid);
                    replacements[pos] = ("WallReinforcedRust", Angle.Zero, null);
                }
            }
            else if (_whitelist.IsValid(config.Computers, uid))
            {
                var helm = HasComp<ShuttleConsoleComponent>(uid);
                if (severity >= Damage.Plating || helm && (breakHelm || console != null) || _random.Prob(destruction))
                {
                    remove.Add(uid);
                    replacements[pos] = ("ComputerBroken", xform.LocalRotation, null);
                }
                else if (helm)
                    console = uid;
            }
            else if (_whitelist.IsValid(config.Machinery, uid))
            {
                if (severity < Damage.Plating && !_random.Prob(destruction))
                {
                    if (bounds is { } footprint)
                    {
                        foreach (var tile in _map.GetLocalTilesIntersecting(grid, grid.Comp, footprint))
                            occupied.Add(tile.GridIndices);
                    }
                    continue;
                }

                remove.Add(uid);
                if (MetaData(uid).EntityPrototype is { } proto &&
                    _prototypes.EnumerateParents(proto, true).FirstOrDefault(p => config.Wreckage.ContainsKey(p.ID)) is { } match)
                    replacements[pos] = (_random.Pick(config.Wreckage[match.ID]), xform.LocalRotation, bounds);
                else if (_random.Prob(config.FrameChance))
                    replacements[pos] = ("MachineFrameDestroyed", xform.LocalRotation, null);
            }
            else if (_whitelist.IsValid(config.Fragile, uid) &&
                     (severity >= Damage.Plating || _random.Prob(config.FragileDamageChance * destruction)))
                remove.Add(uid);
        }

        foreach (var uid in strip)
            Del(uid);

        _repair.GenerateRepairData(grid);

        foreach (var uid in remove)
            Del(uid);

        PlaceWreckage(grid, damage, replacements, occupied);
        return console;
    }

    private void PlaceWreckage(Entity<MapGridComponent> grid, Dictionary<Vector2i, Damage> damage,
        Dictionary<Vector2i, (EntProtoId Id, Angle Rotation, Box2? Bounds)> replacements, HashSet<Vector2i> occupied)
    {
        var footprint = new List<Vector2i>();
        Predicate<Vector2i> blocked = pos => occupied.Contains(pos) || damage.GetValueOrDefault(pos) >= Damage.Lattice ||
                                           _map.GetTileRef(grid, pos).Tile.IsEmpty || IsBlocked(grid, pos);
        foreach (var (pos, replacement) in replacements)
        {
            footprint.Clear();
            if (replacement.Bounds is { } bounds)
            {
                foreach (var tile in _map.GetLocalTilesIntersecting(grid, grid.Comp, bounds, ignoreEmpty: false))
                    footprint.Add(tile.GridIndices);
            }
            else
                footprint.Add(pos);

            if (footprint.Count == 0 || footprint.Exists(blocked))
                continue;

            occupied.UnionWith(footprint);
            SpawnAttachedTo(replacement.Id, _map.GridTileToLocal(grid, grid.Comp, pos), rotation: replacement.Rotation);
        }
    }

    private bool IsBlocked(Entity<MapGridComponent> grid, Vector2i pos)
    {
        foreach (var uid in _map.GetAnchoredEntities(grid, pos))
        {
            if (_tags.HasTag(uid, "Window") || _tags.HasTag(uid, "Wall") ||
                TryComp<PhysicsComponent>(uid, out var body) && body.Hard && (body.CollisionLayer & (int) CollisionGroup.MobMask) != 0)
                return true;
        }

        return false;
    }

    private void ApplyDamage(ShipwreckPrototype config, Entity<MapGridComponent> grid, Dictionary<Vector2i, Damage> damage,
        float destruction)
    {
        var plating = _prototypes.Index<ContentTileDefinition>("PlatingDamaged");
        var lattice = new Tile(_prototypes.Index<ContentTileDefinition>("Lattice").TileId);
        var rock = _prototypes.Index<ContentTileDefinition>("FloorAsteroidSand");
        var changes = new List<(Vector2i, Tile)>(damage.Count);
        foreach (var (pos, severity) in damage)
        {
            if (severity is Damage.Rock or Damage.Sand)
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
                SpawnAttachedTo(_random.Pick(config.Rocks), _map.GridTileToLocal(grid, grid.Comp, pos));
            else if (severity == Damage.Sand)
                _decals.TryAddDecal(_random.Pick(config.Rubble), new EntityCoordinates(grid, pos), out _,
                    rotation: _random.NextAngle().RoundToCardinalAngle(), cleanable: true);
            else if (severity != Damage.Lattice && (severity != Damage.None || _random.Prob(config.GrimeChance * destruction)))
            {
                var decal = _random.Pick(severity == Damage.None ? config.Grime : config.Scars);
                _decals.TryAddDecal(decal, new EntityCoordinates(grid, pos), out _, cleanable: true);
            }
        }
    }

    private bool Populate(ShipwreckPrototype config, VesselPrototype vessel, Entity<MapGridComponent> grid,
        HashSet<Vector2i> occupied, EntityUid? console, float destruction, SurveyPlan? survey)
    {
        var open = new List<Vector2i>();
        var lattice = _prototypes.Index<ContentTileDefinition>("Lattice").TileId;
        var floor = new HashSet<Vector2i>();
        foreach (var tile in _map.GetAllTiles(grid, grid.Comp))
        {
            if (tile.Tile.TypeId == lattice)
                continue;
            floor.Add(tile.GridIndices);

            if (!occupied.Contains(tile.GridIndices) && !IsBlocked(grid, tile.GridIndices))
                open.Add(tile.GridIndices);
        }

        if (open.Count == 0)
            return false;

        _random.Shuffle(open);
        var interior = open.FindLastIndex(p => IsInterior(floor, p));
        if (interior >= 0)
            (open[interior], open[^1]) = (open[^1], open[interior]);
        var crate = SpawnAttachedTo("CrateGenericSteel", NextSpot());
        var fallback = AddComp<WreckDeedComponent>(crate);
        fallback.Grid = grid;
        fallback.Console = console;
        if (console is { } helm)
            AddComp<WreckDeedComponent>(helm).Grid = grid;

        var valuables = new List<EntProtoId>(config.Valuables);
        var rolls = Tier(config, vessel) == WreckTier.Capital ? config.CapitalCacheRolls : config.CacheRolls;
        for (var i = 0; i < rolls && valuables.Count > 0; i++)
            AddLoot(_random.PickAndTake(valuables));
        if (config.FactionLoot.TryGetValue(vessel.Group, out var loot))
        {
            var rare = loot.Rare.Count > 0 && _random.Prob(config.RareFactionLootChance);
            AddLoot(_random.Pick(rare ? loot.Rare : loot.Common));
        }

        if (survey == null)
            SpawnInfestation();

        var salvage = Math.Min(config.MaxSalvage, 1 + floor.Count / config.TilesPerSalvage);
        for (var i = 0; i < salvage && open.Count > 0; i++)
            SpawnAttachedTo(_random.Pick(config.Salvage), NextSpot());

        if (survey != null && !TryPlaceSurvey(grid, survey, floor, open))
            SpawnInfestation();

        foreach (var tile in open)
        {
            if (_random.Prob(config.DebrisChance * destruction))
                SpawnAttachedTo(_random.Pick(config.Debris), _map.GridTileToLocal(grid, grid.Comp, tile));
        }
        return true;

        void SpawnInfestation()
        {
            var infestation = _random.Pick(config.Infestations);
            var mobs = Math.Min(config.MaxMobs, config.MinMobs + floor.Count / config.TilesPerMob);
            for (var i = 0; i < mobs && open.Count > 0; i++)
                SpawnAttachedTo(_random.Pick(infestation), NextSpot());
        }

        EntityCoordinates NextSpot()
        {
            var pos = open[^1];
            open.RemoveAt(open.Count - 1);
            return _map.GridTileToLocal(grid, grid.Comp, pos);
        }

        void AddLoot(EntProtoId id)
        {
            _storage.Insert(SpawnAttachedTo(id, Transform(crate).Coordinates), crate);
        }
    }
}
