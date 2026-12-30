using System.Linq;
using System.Numerics;
using Content.Server.Popups;
using Content.Shared._Mono.Drill;
using Content.Shared.Hands;
using Content.Shared.Hands.EntitySystems;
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
    [DataField(required: true)] public int Power;

    internal EntityUid? Holder;
    internal TimeSpan NextScan;
    internal ProspectPocket? Pocket;
}

public sealed partial class ProspectingSystem
{
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private PopupSystem _popup = default!;

    private HashSet<EntityUid> _heldLasers = new();
    private List<Entity<MapGridComponent>> _nearby = new();
    private List<ProspectRock> _laserFace = new();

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
                if (laser.Pocket != null)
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
            var pocket = ScanLaser(user, laser);
            if (pocket == laser.Pocket)
                continue;
            if (pocket == null || !TryComp<ProspectableAsteroidComponent>(pocket.Grid, out var asteroid))
            {
                ClearLaser(uid, laser);
                continue;
            }
            laser.Pocket = pocket;
            var hud = EnsureComp<LaserSurveyComponent>(user);
            hud.Tool = uid;
            hud.Grid = pocket.Grid;
            hud.Steps = Positions(pocket.Steps);
            hud.Veins = Positions(pocket.Veins);
            hud.Ore = asteroid.Ores[pocket.Ore];
            hud.Progress = CutProgress(pocket);
            Dirty(user, hud);
        }
    }

    private ProspectPocket? ScanLaser(EntityUid user, LaserProspectorComponent laser)
    {
        var origin = _transform.GetMapCoordinates(user);
        var best = laser.Range * laser.Range;
        ProspectPocket? target = null;
        _nearby.Clear();
        _maps.FindGridsIntersecting(origin.MapId, Box2.CenteredAround(origin.Position, new Vector2(laser.Range * 2)),
            ref _nearby, approx: true, includeMap: false);
        foreach (var (grid, tiles) in _nearby)
        {
            if (!TryComp<ProspectableAsteroidComponent>(grid, out var asteroid) || EntityManager.IsQueuedForDeletion(grid))
                continue;

            var world = _transform.GetWorldMatrix(grid);
            if (asteroid.Pockets == null)
            {
                var delta = Vector2.Transform(tiles.LocalAABB.Center, world) - origin.Position;
                if (delta.LengthSquared() < 0.001f ||
                    TraceFace(grid, origin, Vector2.Normalize(delta), laser.Range, user, _laserFace) == null)
                    continue;
                var local = Vector2.Transform(origin.Position, _transform.GetInvWorldMatrix(grid));
                if (Vector2.DistanceSquared(_laserFace[0].Position, local) > laser.Range * laser.Range)
                    continue;
                asteroid.Pockets = AssignPockets(grid, asteroid, _laserFace, local, laser.Range);
            }

            foreach (var pocket in asteroid.Pockets)
            {
                if (pocket.Spent || !Intact(pocket.Support, grid))
                    continue;
                var delta = Vector2.Transform(pocket.Support.Position, world) - origin.Position;
                var distance = delta.LengthSquared();
                if (distance < 0.001f || distance > laser.Range * laser.Range || distance > best && pocket != laser.Pocket)
                    continue;
                if (pocket == laser.Pocket && pocket.Index > 0)
                    return IntactVeins(pocket) ? pocket : null;

                var ray = new CollisionRay(origin.Position, Vector2.Normalize(delta), (int) CollisionGroup.BulletImpassable);
                if (_physics.IntersectRay(origin.MapId, ray, laser.Range, user, false).FirstOrDefault().HitEntity != pocket.Support.Uid ||
                    !IntactVeins(pocket))
                    continue;
                if (pocket == laser.Pocket)
                    return pocket;
                target = pocket;
                best = distance;
            }
        }
        return target;
    }

    private void UpdateLaserMarks(ProspectPocket pocket, SeamProgress progress)
    {
        var query = EntityQueryEnumerator<LaserSurveyComponent>();
        while (query.MoveNext(out var user, out var hud))
        {
            if (hud.Grid != pocket.Grid || hud.Steps[0] != pocket.Steps[0].Position || hud.Progress == progress)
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
