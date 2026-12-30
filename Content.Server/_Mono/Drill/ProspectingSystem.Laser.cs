using System.Linq;
using System.Numerics;
using Content.Server.Gatherable.Components;
using Content.Server.Popups;
using Content.Shared._Mono.Drill;
using Content.Shared.Hands;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mining.Components;
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Drill;

[RegisterComponent]
public sealed partial class LaserProspectorComponent : Component
{
    [DataField(required: true)] public EntProtoId MiningMode;
    [DataField(required: true)] public float Range;
    [DataField(required: true)] public TimeSpan ScanInterval;
    [DataField(required: true)] public int ScanRays;
    [DataField(required: true)] public int Power;

    internal EntityUid? Holder;
    internal TimeSpan NextScan;
    internal ProspectPocket? Pocket;
    internal (EntityUid Grid, ProspectRock Rock, LocId Ore)? Surface;
    private int _scanPhase;

    internal (int Rays, float Offset) NextSweep()
    {
        var rays = Math.Max(1, ScanRays);
        var phases = Math.Max(1, (int) MathF.Ceiling(MathF.Tau * Range / rays));
        var offset = (float) _scanPhase / phases;
        _scanPhase = (_scanPhase + 1) % phases;
        return (rays, offset);
    }
}

public sealed partial class ProspectingSystem
{
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private PopupSystem _popup = default!;

    private HashSet<EntityUid> _heldLasers = new();
    private List<Entity<MapGridComponent>> _nearby = new();
    private List<ProspectRock> _laserFace = new();
    private List<(EntityUid Grid, ProspectRock Rock)> _laserHits = new();

    private void InitializeLasers()
    {
        SubscribeLocalEvent<LaserProspectorComponent, HandSelectedEvent>(OnSelected);
        SubscribeLocalEvent<LaserProspectorComponent, HandDeselectedEvent>((uid, laser, _) => PutAway(uid, laser));
        SubscribeLocalEvent<LaserProspectorComponent, GotUnequippedHandEvent>((uid, laser, _) => PutAway(uid, laser));
        SubscribeLocalEvent<LaserProspectorComponent, ComponentShutdown>((uid, laser, _) => PutAway(uid, laser));
    }

    private void OnSelected(EntityUid uid, LaserProspectorComponent laser, HandSelectedEvent args)
    {
        _heldLasers.Add(uid);
        laser.Holder = args.User;
        laser.NextScan = _timing.CurTime;
    }

    private void PutAway(EntityUid uid, LaserProspectorComponent laser)
    {
        _heldLasers.Remove(uid);
        ClearLaser(uid, laser);
        laser.Holder = null;
    }

    private void ClearLaser(EntityUid uid, LaserProspectorComponent laser)
    {
        laser.Pocket = null;
        laser.Surface = null;
        if (laser.Holder is { } user && TryComp<LaserSurveyComponent>(user, out var hud) && hud.Tool == uid)
            RemComp<LaserSurveyComponent>(user);
    }

    private bool OperatingLaser(EntityUid user, EntityUid tool, LaserProspectorComponent laser)
    {
        return _hands.GetActiveItem(user) == tool && TryComp<ProjectileBatteryAmmoProviderComponent>(tool, out var ammo) &&
               ammo.Prototype == laser.MiningMode && _blocker.CanInteract(user, tool) && _blocker.CanUseHeldEntity(user, tool);
    }

    private bool LaserCanCut(EntityUid tool, ProspectPocket pocket)
    {
        if (!TryComp<LaserProspectorComponent>(tool, out var laser) || laser.Holder is not { } user ||
            laser.Pocket != pocket || !OperatingLaser(user, tool, laser) || !TryComp<TransformComponent>(pocket.Grid, out var grid))
            return false;
        var origin = _transform.GetMapCoordinates(user);
        return grid.MapID == origin.MapId && InRange(pocket,
            Vector2.Transform(origin.Position, _transform.GetInvWorldMatrix(grid)), laser.Range);
    }

    private void RefreshLasers()
    {
        foreach (var uid in _heldLasers)
        {
            if (!TryComp<LaserProspectorComponent>(uid, out var laser) || laser.Holder is not { } user)
                continue;
            if (!OperatingLaser(user, uid, laser))
            {
                if (laser.Pocket != null || laser.Surface != null)
                    ClearLaser(uid, laser);
                continue;
            }
            if (laser.Pocket is { Spent: true } old)
            {
                if (old.Collapsed)
                    _popup.PopupEntity(Loc.GetString("prospecting-collapse"), user, user);
                ClearLaser(uid, laser);
            }
            if (laser.NextScan > _timing.CurTime)
                continue;

            laser.NextScan = _timing.CurTime + laser.ScanInterval;
            var pocket = ScanLaser(user, laser, out var surface);
            if (pocket == laser.Pocket && surface == laser.Surface)
                continue;

            if (pocket == null && surface == null)
            {
                ClearLaser(uid, laser);
                continue;
            }

            var hud = EnsureComp<LaserSurveyComponent>(user);
            hud.Tool = uid;
            if (pocket != null && TryComp<ProspectableAsteroidComponent>(pocket.Grid, out var asteroid))
            {
                hud.Grid = pocket.Grid;
                hud.Steps = Positions(pocket.Steps);
                hud.Veins = Positions(pocket.Veins);
                hud.Ore = asteroid.Ores[pocket.Ore];
                hud.Progress = CutProgress(pocket);
            }
            else if (surface is { } hit)
            {
                hud.Grid = hit.Grid;
                hud.Steps = [];
                hud.Veins = [hit.Rock.Position];
                hud.Ore = hit.Ore;
                hud.Progress = default;
            }
            else
            {
                ClearLaser(uid, laser);
                continue;
            }

            laser.Pocket = pocket;
            laser.Surface = surface;
            Dirty(user, hud);
        }
    }

    private ProspectPocket? ScanLaser(EntityUid user, LaserProspectorComponent laser,
        out (EntityUid Grid, ProspectRock Rock, LocId Ore)? surface)
    {
        surface = null;
        var origin = _transform.GetMapCoordinates(user);
        var best = laser.Range * laser.Range;
        bool Hits(ProspectRock rock, Vector2 delta)
        {
            if (delta.LengthSquared() < 0.001f)
                return false;
            var side = Vector2.Normalize(new Vector2(-delta.Y, delta.X)) * 0.4f;
            return Cast(delta) || Cast(delta + side) || Cast(delta - side);

            bool Cast(Vector2 offset)
            {
                var length = offset.Length();
                var ray = new CollisionRay(origin.Position, offset / length, (int) CollisionGroup.BulletImpassable);
                return _physics.IntersectRay(origin.MapId, ray, MathF.Min(laser.Range, length), user, false)
                    .FirstOrDefault().HitEntity == rock.Uid;
            }
        }

        if (laser.Pocket is { Spent: false } current && Intact(current.Support, current.Grid) &&
            TryComp(current.Grid, out TransformComponent? gridTransform) && gridTransform.MapID == origin.MapId &&
            !EntityManager.IsQueuedForDeletion(current.Grid))
        {
            var delta = Vector2.Transform(current.Support.Position, _transform.GetWorldMatrix(current.Grid)) - origin.Position;
            if (delta.LengthSquared() <= best && (current.Index > 0 || Hits(current.Support, delta)) && IntactVeins(current))
                return current;
        }

        ProspectPocket? target = null;
        _nearby.Clear();
        _maps.FindGridsIntersecting(origin.MapId, Box2.CenteredAround(origin.Position, new Vector2(laser.Range * 2)),
            ref _nearby, approx: true, includeMap: false);
        var traced = false;
        var hasAsteroid = false;
        foreach (var (grid, _) in _nearby)
        {
            if (!TryComp<ProspectableAsteroidComponent>(grid, out var asteroid) || EntityManager.IsQueuedForDeletion(grid))
                continue;

            var local = Vector2.Transform(origin.Position, _transform.GetInvWorldMatrix(grid));
            hasAsteroid = true;
            if (asteroid.Pockets == null)
            {
                if (!traced)
                {
                    TraceLaser(user, origin, laser);
                    traced = true;
                }
                _laserFace.Clear();
                foreach (var (parent, rock) in _laserHits)
                {
                    if (parent == grid && Vector2.DistanceSquared(rock.Position, local) <= laser.Range * laser.Range)
                        _laserFace.Add(rock);
                }
                if (_laserFace.Count == 0)
                    continue;
                asteroid.Pockets = AssignPockets(grid, asteroid, _laserFace, local, laser.Range);
            }

            foreach (var pocket in asteroid.Pockets)
            {
                if (pocket.Spent || pocket == laser.Pocket || !Intact(pocket.Support, grid))
                    continue;
                var distance = Vector2.DistanceSquared(pocket.Support.Position, local);
                if (distance > best)
                    continue;
                if (!traced || !_laserHits.Contains((grid, pocket.Support)))
                {
                    var delta = Vector2.Transform(pocket.Support.Position, _transform.GetWorldMatrix(grid)) - origin.Position;
                    if (!Hits(pocket.Support, delta))
                        continue;
                }
                if (!IntactVeins(pocket))
                    continue;
                target = pocket;
                best = distance;
            }
        }
        if (target != null || !hasAsteroid)
            return target;

        if (laser.Surface is { } previous && TryComp<ProspectableAsteroidComponent>(previous.Grid, out var data) &&
            !EntityManager.IsQueuedForDeletion(previous.Grid) && Intact(previous.Rock, previous.Grid) &&
            !data.Reserved(previous.Rock) && data.Identify(CompOrNull<OreVeinComponent>(previous.Rock.Uid)) == previous.Ore &&
            TryComp(previous.Grid, out TransformComponent? previousGrid) && previousGrid.MapID == origin.MapId)
        {
            var delta = Vector2.Transform(previous.Rock.Position, _transform.GetWorldMatrix(previous.Grid)) - origin.Position;
            if (delta.LengthSquared() <= best && Hits(previous.Rock, delta))
            {
                surface = previous;
                return null;
            }
        }

        if (!traced)
            TraceLaser(user, origin, laser);
        foreach (var (grid, rock) in _laserHits)
        {
            if (!TryComp<ProspectableAsteroidComponent>(grid, out var asteroid) || EntityManager.IsQueuedForDeletion(grid) ||
                asteroid.Identify(CompOrNull<OreVeinComponent>(rock.Uid)) is not { } ore || asteroid.Reserved(rock))
                continue;
            var distance = Vector2.DistanceSquared(Vector2.Transform(rock.Position, _transform.GetWorldMatrix(grid)), origin.Position);
            if (distance > best)
                continue;
            best = distance;
            surface = (grid, rock, ore);
        }
        return null;
    }

    private void TraceLaser(EntityUid user, MapCoordinates origin, LaserProspectorComponent laser)
    {
        _laserHits.Clear();
        var range = laser.Range;
        var (rays, offset) = laser.NextSweep();
        var transforms = GetEntityQuery<TransformComponent>();
        var gatherables = GetEntityQuery<GatherableComponent>();
        for (var i = 0; i < rays; i++)
        {
            var (y, x) = MathF.SinCos((i + offset) * MathF.Tau / rays);
            var ray = new CollisionRay(origin.Position, new Vector2(x, y), (int) CollisionGroup.BulletImpassable);
            var uid = _physics.IntersectRay(origin.MapId, ray, range, user, false).FirstOrDefault().HitEntity;
            if (!transforms.TryComp(uid, out var xform) || !xform.Anchored ||
                !gatherables.TryComp(uid, out var rock) || rock.Gathered || EntityManager.IsQueuedForDeletion(uid))
                continue;

            var hit = (xform.ParentUid, new ProspectRock(uid, xform.LocalPosition));
            if (!_laserHits.Contains(hit))
                _laserHits.Add(hit);
        }
    }

    private void UpdateLaserMarks(ProspectPocket pocket, SeamProgress progress)
    {
        var query = EntityQueryEnumerator<LaserSurveyComponent>();
        while (query.MoveNext(out var user, out var hud))
        {
            if (hud.Grid != pocket.Grid || hud.Steps.Length == 0 || hud.Steps[0] != pocket.Steps[0].Position || hud.Progress == progress)
                continue;

            hud.Progress = progress;
            DirtyField(user, hud, nameof(LaserSurveyComponent.Progress));
        }
    }

    private void LaserFreed(EntityUid uid, LocId ore)
    {
        if (!TryComp<LaserProspectorComponent>(uid, out var laser) || laser.Holder is not { } user)
            return;
        ClearLaser(uid, laser);
        _popup.PopupEntity(Loc.GetString("prospecting-freed", ("ore", Loc.GetString(ore))), user, user);
    }
}
