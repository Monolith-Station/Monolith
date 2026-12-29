/*
 * Ported from eris-webserv/Monolith, pzn_planet_redo (912c26b).
 * Licensed under AGPL-3.0.
 */

// Mono Start
using System.Numerics;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared;
using Robust.Shared.ComponentTrees;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Timing;

namespace Content.Client._CE.ZLevels.Light;

public sealed partial class CEZLightProjectionSystem : EntitySystem
{
    internal const float DeckSpacing = 3f;
    private const float EmitterHeight = 1f;

    [Dependency] private CESharedZLevelsSystem _zLevels = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private LightTreeSystem _lightTrees = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    private CEZProjectedLightOverlay? _overlay;
    private EntityUid _network;
    private uint _frame;
    private List<LightPlane> _planes = new();
    private List<(EntityUid Uid, LightTreeComponent Comp)> _trees = new();
    private List<Entity<SharedPointLightComponent, TransformComponent>> _sources = new();

    internal CEZLevelOpeningCache Openings = new();
    internal IReadOnlyList<LightPlane> Planes => _planes;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<TileChangedEvent>(OnTileChanged);
        SubscribeLocalEvent<MapGridComponent, ComponentRemove>(OnGridRemoved);
        _overlays.AddOverlay(_overlay = new CEZProjectedLightOverlay(EntityManager, this));
    }

    private void OnTileChanged(ref TileChangedEvent args)
    {
        Openings.InvalidateTiles(args.Entity, args.Changes);
    }

    private void OnGridRemoved(Entity<MapGridComponent> grid, ref ComponentRemove args)
    {
        Openings.RemoveGrid(grid.Owner);
    }

    public override void Shutdown()
    {
        if (_overlay is { } overlay)
        {
            _overlays.RemoveOverlay(overlay);
            overlay.Dispose();
            _overlay = null;
        }

        base.Shutdown();
    }

    internal bool TryGetTarget(EntityUid map, out LightPlane target)
    {
        target = default;
        EntityUid network;
        if (TryComp<CEZMapComponent>(map, out var level))
            network = level.NetworkUid;
        else if (!TryComp<CEZTransitMapComponent>(map, out var transit) || !TryGetTransitPlane(transit, out network, out _))
            return false;

        if (_frame != _timing.CurFrame || _network != network)
        {
            if (!TryComp<CEZMapNetworkComponent>(network, out var stack))
                return false;

            BuildPlanes(network, stack);
            _network = network;
            _frame = _timing.CurFrame;
        }

        if (_planes.Count < 2)
            return false;

        foreach (var plane in _planes)
        {
            if (plane.Map != map)
                continue;

            target = plane;
            return plane.LightingEnabled;
        }

        return false;
    }

    internal void CollectProjected(LightPlane target, Box2 worldBounds, List<ProjectedLight> output)
    {
        var maxRadius = _cfg.GetCVar(CVars.MaxLightRadius);
        var treeBounds = worldBounds.Enlarged(maxRadius);
        foreach (var plane in _planes)
        {
            if (plane.Map == target.Map || !plane.LightingEnabled)
                continue;

            var height = (plane.Altitude - target.Altitude) * DeckSpacing + EmitterHeight;
            if (height >= maxRadius || height + (plane.Transit ? 0f : DeckSpacing) <= -maxRadius)
                continue;

            _trees.Clear();
            _lightTrees.GetIntersectingTrees(plane.Id, treeBounds, ref _trees);
            _sources.Clear();
            foreach (var (uid, tree) in _trees)
            {
                if (tree.Tree.Count == 0)
                    continue;

                var local = _transform.GetInvWorldMatrix(uid).TransformBox(worldBounds);
                tree.Tree.QueryAabb(ref _sources, CollectLight, local, approx: true);
            }

            foreach (var entry in _sources)
            {
                if (entry.Comp1 is not PointLightComponent light || !light.Enabled || light.ContainerOccluded ||
                    light.Energy <= 0f || light.Radius <= 0f || light.Color == Color.Black || entry.Comp2.MapUid != plane.Map)
                    continue;

                var sourceAltitude = plane.Altitude;
                // Transit planes already include their grid's elevation.
                if (!plane.Transit)
                    sourceAltitude += _zLevels.GetLocalAltitude(entry.Owner);

                var emitterAltitude = sourceAltitude + EmitterHeight / DeckSpacing;
                var distance = (emitterAltitude - target.Altitude) * DeckSpacing;
                var heightSquared = distance * distance;
                var range = MathF.Min(light.Radius, maxRadius);
                var reachSquared = range * range - heightSquared;
                if (reachSquared <= 0f)
                    continue;

                var (position, rotation) = _transform.GetWorldPositionRotation(entry.Comp2);
                position += rotation.RotateVec(light.Offset);
                var reach = MathF.Sqrt(reachSquared);
                if (!new Circle(position, reach).Intersects(worldBounds))
                    continue;

                output.Add(new ProjectedLight(plane, target, position, rotation, emitterAltitude, heightSquared,
                    reach, range, light, Vector2.DistanceSquared(position, worldBounds.Center) + heightSquared));
            }
        }
    }

    private static bool CollectLight(ref List<Entity<SharedPointLightComponent, TransformComponent>> lights,
        in ComponentTreeEntry<SharedPointLightComponent> entry)
    {
        lights.Add(entry);
        return true;
    }

    private void BuildPlanes(EntityUid network, CEZMapNetworkComponent stack)
    {
        _planes.Clear();
        foreach (var (depth, uid) in stack.ZLevels)
        {
            if (uid is not { } map || !TryComp<CEZMapComponent>(map, out var level) || level.NetworkUid != network ||
                !TryComp<MapComponent>(map, out var mapComp))
            {
                _planes.Add(new LightPlane(EntityUid.Invalid, MapId.Nullspace, depth, false, false, false));
                continue;
            }

            _planes.Add(new LightPlane(map, mapComp.MapId, level.Depth, false, HasComp<CEZCloudLayerComponent>(map),
                mapComp.LightingEnabled));
        }

        var transits = EntityQueryEnumerator<CEZTransitMapComponent, MapComponent>();
        while (transits.MoveNext(out var transitUid, out var transit, out var transitMap))
        {
            if (TryGetTransitPlane(transit, out var owner, out var altitude) && owner == network)
                _planes.Add(new LightPlane(transitUid, transitMap.MapId, altitude, true, false, transitMap.LightingEnabled));
        }

        _planes.Sort(static (a, b) => a.Altitude.CompareTo(b.Altitude));
    }

    private bool TryGetTransitPlane(CEZTransitMapComponent transit, out EntityUid network, out float altitude)
    {
        if (TryComp<CEZMapComponent>(transit.LowerMap, out var lower))
        {
            network = lower.NetworkUid;
            altitude = lower.Depth + _zLevels.GetTransitProgress(transit);
            return true;
        }

        if (TryComp<CEZMapComponent>(transit.UpperMap, out var upper))
        {
            network = upper.NetworkUid;
            altitude = upper.Depth - 1f + _zLevels.GetTransitProgress(transit);
            return true;
        }

        network = default;
        altitude = default;
        return false;
    }

    internal record struct LightPlane(EntityUid Map, MapId Id, float Altitude, bool Transit, bool Cloud, bool LightingEnabled);

    internal record struct ProjectedLight(
        LightPlane Origin,
        LightPlane Target,
        Vector2 Position,
        Angle Rotation,
        float EmitterAltitude,
        float HeightSquared,
        float Reach,
        float Range,
        PointLightComponent Source,
        float DistanceSquared);
}
// Mono End
