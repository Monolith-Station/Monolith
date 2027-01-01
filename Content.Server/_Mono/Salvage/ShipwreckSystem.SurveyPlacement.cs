using System.Linq;
using System.Numerics;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Anomaly.Components;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Random;

namespace Content.Server._Mono.Salvage;

public sealed partial class ShipwreckSystem
{
    private sealed record SurveyPlan(WreckRegion Region, VesselPrototype Hull, WreckSurveySettings Settings,
        WreckSurveyLayout Layout, int Reward);
    private sealed record SurveySite(EntityUid Grid, SurveyPlan Plan, Entity<AnomalyComponent>? Source);

    private Dictionary<EntityUid, SurveySite> _sites = new();

    private SurveyPlan? PlanSurvey(ShipwreckPrototype config, Dictionary<VesselPrototype, float> candidates,
        WreckRegion region, float distance)
    {
        if (config.Survey is not { } survey || survey.Layouts.Count == 0)
            return null;

        foreach (var (recorder, site) in _sites)
        {
            if (!IsSurveyIntact(recorder, site))
                RemoveSurvey(recorder);
            else if (site.Plan.Region.MinDistance == region.MinDistance)
                return null;
        }

        var hulls = new List<VesselPrototype>();
        foreach (var id in survey.Hulls)
        {
            if (_prototypes.TryIndex(id, out var hull) && candidates.ContainsKey(hull) && Tier(config, hull) == WreckTier.Civilian)
                hulls.Add(hull);
        }

        if (hulls.Count == 0)
            return null;

        var missing = survey.Layouts.FindAll(layout => !_sites.Values.Any(site => site.Plan.Layout == layout));
        var layout = _random.Pick(missing.Count > 0 ? missing : survey.Layouts);
        var reward = layout.Reward + (int) (distance / 1000) * survey.RewardPerKm;
        return new SurveyPlan(region, _random.Pick(hulls), survey, layout, reward);
    }

    private bool TryPlaceSurvey(Entity<MapGridComponent> grid, SurveyPlan survey,
        HashSet<Vector2i> floor, List<Vector2i> open)
    {
        var layout = survey.Layout;
        var spots = ReachableDeck(grid, floor, open);
        if (spots.Count == 0)
            return false;

        Entity<AnomalyComponent>? source = null;
        var recorderTile = _random.PickAndTake(spots);
        if (layout.Signal is { } signal)
        {
            var separation = signal.MinSeparation * signal.MinSeparation;
            var targets = spots.FindAll(p => (p - recorderTile).LengthSquared >= separation);
            if (targets.Count == 0 || spots.Count < 2)
                return false;

            var tile = _random.Pick(targets);
            spots.Remove(tile);
            var emitterTile = spots.MinBy(p => (p - recorderTile).LengthSquared);
            spots.Remove(emitterTile);
            Place(signal.Emitter, emitterTile);
            var uid = Place(signal.Source, tile);
            source = (uid, Comp<AnomalyComponent>(uid));
        }

        var recorder = Place(layout.Recorder, recorderTile);
        _sites.Add(recorder, new SurveySite(grid, survey, source));
        _surveysChanged = true;
        if (spots.Count > 0 && _random.Prob(layout.ArtifactChance))
            Place(survey.Settings.Artifact, _random.Pick(spots));
        return true;

        EntityUid Place(string prototype, Vector2i tile)
        {
            open.Remove(tile);
            return SpawnAttachedTo(prototype, _map.GridTileToLocal(grid, grid.Comp, tile));
        }
    }

    private List<Vector2i> ReachableDeck(Entity<MapGridComponent> grid, HashSet<Vector2i> floor, List<Vector2i> open)
    {
        var bounds = grid.Comp.LocalAABB.Enlarged(1);
        var passable = open.ToHashSet();
        var visited = new HashSet<Vector2i>();
        var queue = new Queue<Vector2i>();
        var bodies = new HashSet<EntityUid>();
        var spots = new List<Vector2i>();
        var sand = _tiles["FloorAsteroidSand"].TileId;
        queue.Enqueue(bounds.BottomLeft.Floored());
        while (queue.TryDequeue(out var pos))
        {
            if (!bounds.Contains((Vector2) pos + new Vector2(0.5f)) || !visited.Add(pos))
                continue;

            var tile = _map.GetTileRef(grid, pos).Tile;
            if (!tile.IsEmpty && !passable.Contains(pos))
                continue;

            bodies.Clear();
            _lookup.GetLocalEntitiesIntersecting(grid, pos, bodies, flags: LookupFlags.Uncontained, gridComp: grid.Comp);
            if (BlocksBoarding(bodies))
                continue;

            if (!tile.IsEmpty && tile.TypeId != sand && IsInterior(floor, pos))
                spots.Add(pos);

            queue.Enqueue(pos + Vector2i.Left);
            queue.Enqueue(pos + Vector2i.Right);
            queue.Enqueue(pos + Vector2i.Up);
            queue.Enqueue(pos + Vector2i.Down);
        }
        return spots;
    }

    private bool BlocksBoarding(HashSet<EntityUid> bodies)
    {
        foreach (var uid in bodies)
        {
            if (TryComp<PhysicsComponent>(uid, out var body) && body.CanCollide && body.Hard &&
                (body.CollisionLayer & (int) CollisionGroup.MobMask) != 0)
                return true;
        }
        return false;
    }
}
