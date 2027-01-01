using System.Numerics;
using Content.Server.Fluids.Components;
using Content.Server.Fluids.EntitySystems;
using Content.Server.Spreader;
using Content.Shared._Mono.Clothing;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Fluids.Components;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Content.Shared.Tag;
using Robust.Shared.Containers;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Clothing;

public record struct ShotBleed(WallFaceRunoff? Wall, FixedPoint2 Volume);

public record struct FloorImpact(Entity<MapGridComponent> Grid, Vector2i Tile, Direction Direction, Color Tint, float Fraction);

public sealed class WallFaceRunoff(WallRunoffComponent owner, Direction face, EntityUid grid, Vector2i tile)
{
    public WallRunoffComponent Owner = owner;
    public Direction Face = face;
    public EntityUid Grid = grid;
    public Vector2i Tile = tile;
    public Solution? Liquid;
    public bool Deleted => Owner.Deleted || !Owner.Faces.Contains(this);
}

[RegisterComponent]
public sealed partial class WallRunoffComponent : Component
{
    public List<WallFaceRunoff> Faces = new();
    public List<WallSplatter> Marks = new();
    public bool Pending;

    public FixedPoint2 Volume
    {
        get
        {
            var total = FixedPoint2.Zero;
            foreach (var face in Faces)
                total += face.Liquid?.Volume ?? FixedPoint2.Zero;
            return total;
        }
    }
}

[RegisterComponent]
public sealed partial class RunoffPuddleComponent : Component
{
}

[RegisterComponent]
public sealed partial class DrySplatterComponent : Component
{
    public TimeSpan Expires;
}

public sealed partial class ShotSplatterSystem : EntitySystem
{
    [Dependency] private ClothingStainSystem _stains = default!;
    [Dependency] private PuddleSystem _puddles = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private TagSystem _tags = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;

    private EdgeShape _path = new();

    private struct WallPath : IFixtureQueryCallback<(EntityUid Victim, EntityUid Wall)>
    {
        public bool Invoke(ref (EntityUid Victim, EntityUid Wall) ends, in FixtureProxy fixture)
        {
            return fixture.Entity == ends.Victim || fixture.Entity == ends.Wall;
        }
    }

    private sealed class SpreadImpact(EntityUid wall, Direction face, TimeSpan expires, float roll)
    {
        public EntityUid Wall = wall;
        public Direction Face = face;
        public TimeSpan Expires = expires;
        public float Roll = roll;
        public float Damage;
        public WallFaceRunoff? Runoff;
        public WallSplatter Layer;
    }

    private Dictionary<(EntityUid Source, EntityUid Target), SpreadImpact> _spreads = new();
    private Dictionary<EntityUid, (Color Tint, byte Size, Direction Direction)> _pending = new();
    private Dictionary<(EntityUid Grid, Vector2i Tile), Solution> _excess = new();
    private Queue<(EntityUid Grid, Vector2i Tile)> _retries = new();
    private TimeSpan _nextUpdate;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PostGridSplitEvent>(OnGridSplit);
        SubscribeLocalEvent<WallRunoffComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<ShotSplatterComponent, ComponentShutdown>(OnMarkShutdown);
        SubscribeLocalEvent<WallRunoffComponent, EntityUnpausedEvent>(OnUnpaused);
        SubscribeLocalEvent<DrySplatterComponent, EntityUnpausedEvent>(OnFloorUnpaused);
        SubscribeLocalEvent<PuddleComponent, MapInitEvent>(OnPuddle);
    }

    public ShotBleed Impact(EntityUid uid, Vector2 direction, DamageSpecifier delta, FixedPoint2 bleed,
        Solution blood, out FloorImpact? floorImpact, EntityUid? spreadSource = null)
    {
        floorImpact = null;
        if (!TryComp<ClothingStainSourceComponent>(uid, out var source) ||
            !_stains.TryGetPigment(source, blood, out var color, out var strength))
            return default;

        var xform = Transform(uid);
        if (xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid) ||
            xform.ParentUid != grid && _containers.IsEntityOrParentInContainer(uid, xform: xform))
            return default;

        var style = _prototypes.Index<ShotSplatterPrototype>("Default");
        var damage = FixedPoint2.Zero;
        foreach (var type in style.ImpactTypes)
        {
            if (delta.DamageDict.TryGetValue(type, out var amount) && amount > 0)
                damage += amount;
        }

        if (damage <= 0 || style.FullDamage <= 0 || style.Sprites.Length == 0)
            return default;

        var fraction = Math.Min(1f, damage.Float() / style.FullDamage);
        var rotation = _transform.GetWorldRotation(grid);
        var lengthSquared = direction.LengthSquared();
        var local = lengthSquared > 0 && float.IsFinite(lengthSquared)
            ? (-rotation).RotateVec(Vector2.Normalize(direction))
            : Vector2.Zero;
        var tint = color.WithAlpha(strength);
        var tile = _map.GetTileRef(grid, mapGrid, xform.Coordinates);
        if (!tile.Tile.IsEmpty && !_turf.IsSpace(tile))
            floorImpact = new FloorImpact((grid, mapGrid), tile.GridIndices, local.GetDir(), tint, fraction);

        if (style.WallOffsets.Length == 0 || style.WallFullDamage <= 0 || style.WallRange <= 0)
            return default;

        SpreadImpact? spread = null;
        if (spreadSource is { } sourceId && _spreads.TryGetValue((sourceId, uid), out spread) &&
            spread.Expires <= _timing.CurTime)
        {
            _spreads.Remove((sourceId, uid));
            spread = null;
        }

        var origin = _transform.GetMapCoordinates(xform);
        var pathTransform = new Robust.Shared.Physics.Transform(origin.Position, rotation);
        var query = new FixtureQueryArgs(new QueryFilter
        {
            MaskBits = (int) (CollisionGroup.Opaque | CollisionGroup.Impassable | CollisionGroup.HighImpassable),
        }, IgnoreShapeSkin: true);
        var position = _map.LocalToGrid(grid, mapGrid, xform.Coordinates);
        var bounds = Box2.CenteredAround(position, new Vector2(2 * style.WallRange));
        var best = float.NegativeInfinity;
        var wallDistance = 0f;
        var selected = EntityUid.Invalid;
        var face = Direction.Invalid;
        var floor = tile.GridIndices;
        foreach (var wall in _map.GetLocalAnchoredEntities(grid, mapGrid, bounds))
        {
            if ((spread != null && wall != spread.Wall) || !_tags.HasTag(wall, "Wall") || EntityManager.IsQueuedForDeletion(wall))
                continue;

            var wallXform = Transform(wall);
            var offset = wallXform.LocalPosition - position;
            var distance = offset.Length();
            if (distance <= 0 || distance > style.WallRange)
                continue;

            var unit = offset / distance;
            var score = Vector2.Dot(local, unit) - distance / style.WallRange;
            if (score <= best)
                continue;

            var side = unit.ToWorldAngle().GetCardinalDir();
            if (spread != null && spread.Face != side)
                continue;

            var adjacent = _map.GetTileRef(grid, mapGrid, wallXform.Coordinates).GridIndices - side.ToIntVec();
            var target = _map.GetTileRef(grid, mapGrid, adjacent);
            if (target.Tile.IsEmpty || _turf.IsSpace(target))
                continue;

            var ends = (uid, wall);
            _path.SetTwoSided(Vector2.Zero, offset);
            if (!_lookup.ForEachFixtureIntersecting(origin.MapId, _path, pathTransform, ref ends, new WallPath(), query))
                continue;

            selected = wall;
            wallDistance = distance;
            face = side;
            floor = adjacent;
            best = score;
            if (spread != null)
                break;
        }

        if (!selected.IsValid())
            return default;

        var wallDamage = damage.Float();
        if (spreadSource is { } group)
        {
            if (spread == null)
            {
                if (_spreads.Count >= style.MaxPendingSpreads)
                    return default;

                spread = new SpreadImpact(selected, face, _timing.CurTime + style.SpreadWindow, _random.NextFloat());
                _spreads.Add((group, uid), spread);
            }

            spread.Damage += wallDamage;
            wallDamage = spread.Damage;
        }

        var wallFraction = Math.Min(1f, wallDamage / style.WallFullDamage);
        var size = delta.DamageDict.TryGetValue("Piercing", out var piercing) && piercing > 0
            ? Diameter(style.PiercingWallMinDiameter, style.WallDiameter, MathF.Pow(wallFraction, style.PiercingWallSizeExponent))
            : Diameter(style.WallMinDiameter, style.WallDiameter, wallFraction);
        if (spread?.Runoff is { } previous)
        {
            if (previous.Deleted || previous.Grid != grid || previous.Tile != floor)
                return default;

            var index = previous.Owner.Marks.IndexOf(spread.Layer);
            if (index < 0)
                return default;

            if (size > spread.Layer.Diameter)
            {
                spread.Layer.Diameter = size;
                previous.Owner.Marks[index] = spread.Layer;
                previous.Owner.Pending = true;
            }
            return new ShotBleed(previous, bleed);
        }

        var distanceFactor = wallDistance <= style.NearbyWallRange ? 0f :
            (wallDistance - style.NearbyWallRange) / (style.WallRange - style.NearbyWallRange);
        var certainDamage = MathHelper.Lerp(style.NearbyWallChanceDamage, style.WallFullDamage, distanceFactor);
        if (wallDamage < certainDamage &&
            (spread?.Roll ?? _random.NextFloat()) >= MathF.Pow(wallDamage / certainDamage, style.WallChanceExponent))
            return default;

        if (!TryComp<WallRunoffComponent>(selected, out var runoff))
        {
            if (Count<WallRunoffComponent>() >= style.MaxActiveWalls &&
                ((wallFraction < 1 && wallDistance > style.NearbyWallRange) || !RetireWall()))
                return default;

            runoff = AddComp<WallRunoffComponent>(selected);
        }

        Expire(runoff, grid);
        WallFaceRunoff? receiving = null;
        foreach (var existing in runoff.Faces)
        {
            if (existing.Face == face)
            {
                receiving = existing;
                break;
            }
        }

        if (receiving != null && receiving.Tile != floor)
        {
            RemoveFace(runoff, receiving);
            receiving = null;
        }

        if (receiving == null)
        {
            receiving = new WallFaceRunoff(runoff, face, grid, floor);
            runoff.Faces.Add(receiving);
        }

        MarkWall(selected, receiving, style, tint, size, wallFraction >= 1, spread);
        return new ShotBleed(receiving, bleed);
    }

    private void MarkWall(EntityUid uid, WallFaceRunoff receiving, ShotSplatterPrototype style,
        Color tint, byte size, bool fullSize, SpreadImpact? spread)
    {
        var mark = EnsureComp<ShotSplatterComponent>(uid);
        var runoff = receiving.Owner;
        var marks = runoff.Marks;
        var variants = Math.Min(style.Sprites.Length, byte.MaxValue + 1);
        var capacity = Math.Min(style.WallOffsets.Length, variants);
        var slot = marks.Count == 0 ? 0 : (marks[^1].Slot + 1) % capacity;
        var variant = marks.Count == 0 ? _random.Next(variants) : (marks[^1].Variant + 1) % variants;
        var evicted = marks.Count >= capacity;
        while (marks.Count >= capacity)
            marks.RemoveAt(0);

        for (var i = 0; i < marks.Count; i++)
        {
            if (marks[i].Slot != slot && marks[i].Variant != variant)
                continue;

            if (marks[i].Slot == slot)
                slot = (slot + 1) % capacity;
            if (marks[i].Variant == variant)
                variant = (variant + 1) % variants;
            i = -1;
        }

        marks.Add(new WallSplatter(_timing.CurTime + style.RunoffDelay, tint, size, (byte) variant, (byte) slot, receiving.Face));
        if (evicted)
            DrainUnused(runoff);
        if (spread != null)
        {
            spread.Runoff = receiving;
            spread.Layer = marks[^1];
        }

        if (mark.WallMarks.Length > 0 && _timing.CurTime < mark.NextRefresh &&
            (!fullSize || mark.WallMarks[^1].Diameter >= size))
        {
            runoff.Pending = true;
            return;
        }

        PublishWall(uid, runoff, mark, style);
        if (spread != null && !fullSize && spread.Expires < mark.NextRefresh)
            mark.NextRefresh = spread.Expires;
    }

    private void PublishWall(EntityUid uid, WallRunoffComponent runoff, ShotSplatterComponent mark, ShotSplatterPrototype style)
    {
        runoff.Pending = false;
        mark.WallMarks = runoff.Marks.ToArray();
        mark.NextRefresh = _timing.CurTime + style.RefreshInterval;
        Dirty(uid, mark);
    }

    private bool RetireWall()
    {
        var oldest = EntityUid.Invalid;
        var deadline = TimeSpan.MaxValue;
        var hasLiquid = true;
        var walls = EntityQueryEnumerator<WallRunoffComponent>();
        while (walls.MoveNext(out var uid, out var runoff))
        {
            if (runoff.Marks.Count == 0)
            {
                oldest = uid;
                break;
            }

            var wet = runoff.Volume > 0;
            var end = runoff.Marks[^1].Expires;
            if (wet && !hasLiquid || wet == hasLiquid && end >= deadline)
                continue;

            oldest = uid;
            hasLiquid = wet;
            deadline = end;
        }

        if (!oldest.IsValid())
            return false;

        ClearWall(oldest);
        return true;
    }

    internal void ClearWall(EntityUid uid)
    {
        RemComp<ShotSplatterComponent>(uid);
        RemComp<WallRunoffComponent>(uid);
    }

    public void MarkFloor(FloorImpact impact)
    {
        var (grid, tile, direction, tint, fraction) = impact;
        if (grid.Comp.Deleted || TerminatingOrDeleted(grid.Owner))
            return;

        var style = _prototypes.Index<ShotSplatterPrototype>("Default");
        var host = EntityUid.Invalid;
        foreach (var uid in _map.GetAnchoredEntities(grid, tile))
        {
            if (HasComp<PuddleComponent>(uid) && !EntityManager.IsQueuedForDeletion(uid))
            {
                host = uid;
                break;
            }

            if (TryComp<DrySplatterComponent>(uid, out var dry) && !EntityManager.IsQueuedForDeletion(uid))
            {
                dry.Expires = _timing.CurTime + style.DryFloorLifetime;
                host = uid;
                break;
            }
        }

        if (!host.IsValid())
        {
            if (Count<DrySplatterComponent>() >= style.MaxDryFloors && (fraction < 1 || !RetireFloor()))
                return;

            host = SpawnAttachedTo("ImpactFloorSplatter", _map.GridTileToLocal(grid.Owner, grid.Comp, tile));
            Comp<DrySplatterComponent>(host).Expires = _timing.CurTime + style.DryFloorLifetime;
        }

        MarkFloor(host, style, direction, tint, fraction);
    }

    private bool RetireFloor()
    {
        var oldest = EntityUid.Invalid;
        var deadline = TimeSpan.MaxValue;
        var floors = EntityQueryEnumerator<DrySplatterComponent>();
        while (floors.MoveNext(out var uid, out var dry))
        {
            if (dry.Expires >= deadline)
                continue;

            oldest = uid;
            deadline = dry.Expires;
        }

        if (!oldest.IsValid())
            return false;

        RemComp<DrySplatterComponent>(oldest);
        QueueDel(oldest);
        return true;
    }

    private void OnPuddle(EntityUid uid, PuddleComponent component, MapInitEvent args)
    {
        if (Count<DrySplatterComponent>() == 0)
            return;

        var xform = Transform(uid);
        if (xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid))
            return;

        foreach (var floor in _map.GetAnchoredEntities(grid, mapGrid, xform.Coordinates))
        {
            if (!HasComp<DrySplatterComponent>(floor) || !TryComp<ShotSplatterComponent>(floor, out var dry))
                continue;

            var wet = EnsureComp<ShotSplatterComponent>(uid);
            wet.Direction = dry.Direction;
            wet.Variant = dry.Variant;
            wet.Diameter = dry.Diameter;
            wet.Tint = dry.Tint;
            wet.NextRefresh = dry.NextRefresh;
            if (_pending.Remove(floor, out var pending))
                _pending[uid] = pending;
            Dirty(uid, wet);
            RemComp<ShotSplatterComponent>(floor);
            QueueDel(floor);
            return;
        }
    }

    private static byte Diameter(int minimum, int maximum, float fraction)
    {
        var pixels = minimum + fraction * (maximum - minimum);
        return (byte) Math.Clamp(2 * (int) MathF.Round(pixels / 2), 2, 254);
    }

    private void MarkFloor(EntityUid uid, ShotSplatterPrototype style, Direction direction, Color tint, float fraction)
    {
        var size = Diameter(style.MinDiameter, style.FloorDiameter, fraction);
        var mark = EnsureComp<ShotSplatterComponent>(uid);
        if (mark.Diameter > 0)
        {
            if (!_pending.Remove(uid, out var previous))
                previous = (mark.Tint, mark.Diameter, mark.Direction);

            if (tint != previous.Tint)
                tint = Color.InterpolateBetween(previous.Tint, tint, (float) size / (previous.Size + size));

            var recent = _timing.CurTime < mark.NextRefresh;
            if (size < previous.Size)
            {
                size = previous.Size;
                direction = previous.Direction;
            }

            if (recent && (fraction < 1 || size <= mark.Diameter))
            {
                if (size != mark.Diameter || tint != mark.Tint)
                    _pending[uid] = (tint, size, direction);
                return;
            }

            if (fraction < 1 && size == mark.Diameter && tint == mark.Tint)
                return;
        }

        var count = style.Sprites.Length;
        var variant = _random.Next(count);
        if (mark.Diameter > 0 && variant == mark.Variant)
            variant = (variant + 1) % count;

        mark.Direction = direction;
        mark.NextRefresh = _timing.CurTime + style.RefreshInterval;
        mark.Variant = (byte) variant;
        mark.Diameter = size;
        mark.Tint = tint;
        Dirty(uid, mark);
    }

    public bool TrySpillImpact(EntityUid uid, ShotBleed shot, FixedPoint2 bloodVolume, Solution spill)
    {
        if (shot.Wall is not { Deleted: false } wall || bloodVolume <= 0)
            return false;

        var style = _prototypes.Index<ShotSplatterPrototype>("Default");
        var share = Math.Min(1f, shot.Volume.Float() / bloodVolume.Float()) * Math.Clamp(style.WallFraction, 0, 1);
        var amount = spill.Volume * share;
        if (amount <= 0)
            return false;

        var portion = spill.SplitSolution(amount);
        if (wall.Liquid == null)
            wall.Liquid = portion;
        else
            wall.Liquid.AddSolution(portion, _prototypes);

        var coordinates = Transform(uid).Coordinates;
        if (_transform.GetGrid(coordinates) is { } grid && TryComp<MapGridComponent>(grid, out var mapGrid))
            Spill(grid, _map.GetTileRef(grid, mapGrid, coordinates).GridIndices, spill, borrowed: true);

        var excess = wall.Owner.Volume - style.MaxWallVolume;
        if (excess > 0)
            Spill(wall.Grid, wall.Tile, wall.Liquid.SplitSolution(excess));

        return true;
    }

    private void OnMarkShutdown(Entity<ShotSplatterComponent> ent, ref ComponentShutdown args)
    {
        _pending.Remove(ent.Owner);
    }

    private void FlushPigments()
    {
        if (_pending.Count == 0)
            return;

        var interval = _prototypes.Index<ShotSplatterPrototype>("Default").RefreshInterval;
        foreach (var (uid, pending) in _pending)
        {
            if (!TryComp<ShotSplatterComponent>(uid, out var mark) || mark.NextRefresh > _timing.CurTime || IsPaused(uid))
                continue;

            _pending.Remove(uid);
            mark.Tint = pending.Tint;
            mark.Diameter = pending.Size;
            mark.Direction = pending.Direction;
            mark.NextRefresh = _timing.CurTime + interval;
            Dirty(uid, mark);
        }
    }

    public override void Update(float frameTime)
    {
        if (_timing.CurTime < _nextUpdate)
            return;

        _nextUpdate = _timing.CurTime + TimeSpan.FromMilliseconds(250);
        foreach (var (key, spread) in _spreads)
        {
            if (spread.Expires <= _timing.CurTime)
                _spreads.Remove(key);
        }
        FlushPigments();
        var floors = EntityQueryEnumerator<DrySplatterComponent, TransformComponent>();
        while (floors.MoveNext(out var floorUid, out var floor, out var transform))
        {
            if (!transform.Anchored || floor.Expires <= _timing.CurTime)
                QueueDel(floorUid);
        }

        if (_retries.Count == 0 && Count<WallRunoffComponent>() == 0)
            return;

        var style = _prototypes.Index<ShotSplatterPrototype>("Default");
        var retries = Math.Min(_retries.Count, style.RunoffRetryBudget);
        for (var i = 0; i < retries; i++)
        {
            var key = _retries.Dequeue();
            var remainder = _excess[key];
            _excess.Remove(key);
            Spill(key.Grid, key.Tile, remainder, false);
        }

        var query = EntityQueryEnumerator<WallRunoffComponent, ShotSplatterComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var runoff, out var mark, out var xform))
        {
            Expire(runoff, xform.GridUid);
            if (runoff.Marks.Count > 0 && xform.Anchored)
            {
                if (runoff.Pending && mark.NextRefresh <= _timing.CurTime)
                    PublishWall(uid, runoff, mark, style);
                continue;
            }

            ClearWall(uid);
        }
    }

    private void OnGridSplit(ref PostGridSplitEvent args)
    {
        if (Count<WallRunoffComponent>() == 0 && _retries.Count == 0)
            return;

        var original = Comp<MapGridComponent>(args.OldGrid);
        var split = Comp<MapGridComponent>(args.Grid);
        var count = _retries.Count;
        for (var i = 0; i < count; i++)
        {
            var key = _retries.Dequeue();
            if (key.Grid == args.OldGrid)
            {
                var center = _map.GridTileToLocal(args.OldGrid, original, key.Tile);
                var tile = _map.GetTileRef(args.Grid, split, center);
                if (!tile.Tile.IsEmpty)
                {
                    var liquid = _excess[key];
                    _excess.Remove(key);
                    key = (args.Grid, tile.GridIndices);
                    _excess.Add(key, liquid);
                }
            }
            _retries.Enqueue(key);
        }

        var query = AllEntityQuery<WallRunoffComponent>();
        while (query.MoveNext(out _, out var runoff))
        {
            foreach (var face in runoff.Faces)
            {
                if (face.Grid != args.OldGrid)
                    continue;

                var center = _map.GridTileToLocal(args.OldGrid, original, face.Tile);
                var tile = _map.GetTileRef(args.Grid, split, center);
                if (tile.Tile.IsEmpty)
                    continue;

                face.Grid = args.Grid;
                face.Tile = tile.GridIndices;
            }
        }
    }

    private void OnFloorUnpaused(Entity<DrySplatterComponent> ent, ref EntityUnpausedEvent args)
    {
        ent.Comp.Expires += args.PausedTime;
    }

    private void OnUnpaused(Entity<WallRunoffComponent> ent, ref EntityUnpausedEvent args)
    {
        if (TryComp<ShotSplatterComponent>(ent, out var mark))
        {
            var marks = ent.Comp.Marks;
            for (var i = 0; i < marks.Count; i++)
            {
                var layer = marks[i];
                layer.Expires += args.PausedTime;
                marks[i] = layer;
            }
            PublishWall(ent.Owner, ent.Comp, mark, _prototypes.Index<ShotSplatterPrototype>("Default"));
        }
    }

    private void Expire(WallRunoffComponent runoff, EntityUid? grid)
    {
        for (var i = runoff.Faces.Count - 1; i >= 0; i--)
        {
            var face = runoff.Faces[i];
            if (face.Grid != grid)
                RemoveFace(runoff, face);
        }

        var marks = runoff.Marks;
        if (marks.Count == 0 || marks[0].Expires > _timing.CurTime)
            return;

        while (marks.Count > 0 && marks[0].Expires <= _timing.CurTime)
            marks.RemoveAt(0);
        DrainUnused(runoff);
    }

    internal void RemoveFace(WallRunoffComponent runoff, WallFaceRunoff face)
    {
        for (var i = runoff.Marks.Count - 1; i >= 0; i--)
        {
            if (runoff.Marks[i].Face == face.Face)
                runoff.Marks.RemoveAt(i);
        }
        runoff.Pending = true;
        runoff.Faces.Remove(face);
        Drain(face);
    }

    private void DrainUnused(WallRunoffComponent runoff, bool cleaned = false)
    {
        for (var i = runoff.Faces.Count - 1; i >= 0; i--)
        {
            var face = runoff.Faces[i];
            var used = false;
            foreach (var layer in runoff.Marks)
            {
                if (layer.Face == face.Face)
                {
                    used = true;
                    break;
                }
            }
            if (used)
                continue;

            runoff.Faces.RemoveAt(i);
            if (!cleaned)
                Drain(face);
        }
    }

    public void CleanWall(EntityUid uid, WallRunoffComponent runoff, ShotSplatterComponent mark, Vector2 observer)
    {
        Expire(runoff, Transform(uid).GridUid);
        for (var i = runoff.Marks.Count - 1; i >= 0; i--)
        {
            if (runoff.Marks[i].IsFacing(observer))
                runoff.Marks.RemoveAt(i);
        }
        DrainUnused(runoff, cleaned: true);
        if (runoff.Marks.Count > 0)
            PublishWall(uid, runoff, mark, _prototypes.Index<ShotSplatterPrototype>("Default"));
        else
            ClearWall(uid);
    }

    private void OnShutdown(Entity<WallRunoffComponent> ent, ref ComponentShutdown args)
    {
        foreach (var face in ent.Comp.Faces)
            Drain(face);
    }

    private void Drain(WallFaceRunoff runoff)
    {
        if (runoff.Liquid is not { } liquid)
            return;

        runoff.Liquid = null;
        Spill(runoff.Grid, runoff.Tile, liquid);
    }

    private void Spill(EntityUid grid, Vector2i tile, Solution liquid, bool react = true, bool borrowed = false)
    {
        if (liquid.Volume <= 0 || !TryComp<MapGridComponent>(grid, out var mapGrid) || TerminatingOrDeleted(grid))
            return;

        var floor = _map.GetTileRef(grid, mapGrid, tile);
        if (floor.Tile.IsEmpty || _turf.IsSpace(floor))
            return;

        if (react)
            _puddles.DoTileReactions(floor, liquid);

        if (liquid.Volume <= 0)
            return;

        if (!_puddles.TryGetPuddle(floor, out var uid))
        {
            foreach (var entity in _map.GetAnchoredEntities(grid, mapGrid, tile))
            {
                if (HasComp<EvaporationSparkleComponent>(entity))
                    QueueDel(entity);
            }
            uid = SpawnAttachedTo("Puddle", _map.GridTileToLocal(grid, mapGrid, tile));
        }

        if (!EntityManager.IsQueuedForDeletion(uid) && TryComp<PuddleComponent>(uid, out var puddle) &&
            _solutions.ResolveSolution(uid, puddle.SolutionName, ref puddle.Solution, out var target) &&
            target.AvailableVolume > 0 && _solutions.TryTransferSolution(puddle.Solution.Value, liquid, liquid.Volume))
        {
            EnsureComp<RunoffPuddleComponent>(uid);
            EnsureComp<ActiveEdgeSpreaderComponent>(uid);
        }

        if (liquid.Volume <= 0)
            return;

        var key = (grid, tile);
        if (_excess.TryGetValue(key, out var remainder))
            remainder.AddSolution(liquid, _prototypes);
        else
        {
            _excess.Add(key, borrowed ? liquid.Clone() : liquid);
            _retries.Enqueue(key);
        }
    }
}
