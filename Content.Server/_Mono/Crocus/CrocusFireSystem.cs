using Content.Server.Spreader;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._ES.TileFires;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Fluids.Components;
using Content.Shared.Light.Components;
using Content.Shared.Maps;
using Content.Shared.Weather;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Crocus;

public sealed partial class CrocusFireSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedWeatherSystem _weather = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private IGameTiming _timing = default!;

    private TimeSpan _nextUpdate;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ESTileFireComponent, EntityTerminatingEvent>(OnBurnedOut);
    }

    public void ConfigureFire(EntityUid? map, TileRef tile, ESTileFireComponent fire)
    {
        if (!TryComp<CrocusFireComponent>(map, out var rules))
            return;

        fire.SmolderDeleteFireChance = 1f;
        if (CanBurn(rules, tile))
        {
            fire.MinSmolderTime = rules.MinBurnTime;
            fire.MaxSmolderTime = rules.MaxBurnTime;
            return;
        }

        fire.MinSmolderTime = fire.MaxSmolderTime = rules.PatchTime;
        fire.BaseSpreadChance = 0f;
    }

    private bool CanBurn(CrocusFireComponent rules, TileRef tile)
    {
        return rules.Grass.Contains(_turf.GetContentTileDefinition(tile).ID) &&
               !rules.Scorched.Contains((tile.GridUid, tile.GridIndices));
    }

    public void FilterSpread(EntityUid uid, ref SpreadNeighborsEvent args, out EntityUid? crocusMap)
    {
        crocusMap = null;
        var neighbors = args.NeighborFreeTiles;
        if (neighbors.Count == 0)
            return;

        var xform = Transform(uid);
        if (!TryComp<CrocusFireComponent>(xform.MapUid, out var rules))
            return;

        crocusMap = xform.MapUid;
        if (xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid) ||
            !CanBurn(rules, _map.GetTileRef((grid, mapGrid), xform.Coordinates)))
        {
            neighbors.Clear();
            return;
        }

        for (var i = neighbors.Count - 1; i >= 0; i--)
        {
            if (!CanBurn(rules, neighbors[i].Tile))
                neighbors.RemoveAt(i);
        }
    }

    private void OnBurnedOut(Entity<ESTileFireComponent> ent, ref EntityTerminatingEvent args)
    {
        var xform = Transform(ent);
        if (!TryComp<CrocusFireComponent>(xform.MapUid, out var rules) ||
            xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid) ||
            TerminatingOrDeleted(grid))
            return;

        var tile = _map.GetTileRef((grid, mapGrid), xform.Coordinates);
        if (!CanBurn(rules, tile))
            return;

        rules.Scorched.Add((grid, tile.GridIndices));
        rules.Recovery.Enqueue((grid, tile.GridIndices, _timing.CurTime + rules.ScorchTime));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        if (now < _nextUpdate)
            return;

        _nextUpdate = now + TimeSpan.FromSeconds(1);
        var raining = false;
        var maps = EntityQueryEnumerator<CrocusFireComponent>();
        while (maps.MoveNext(out var map, out var rules))
        {
            while (rules.Recovery.TryPeek(out var entry) && entry.Until <= now)
            {
                rules.Recovery.Dequeue();
                rules.Scorched.Remove((entry.Grid, entry.Tile));
            }

            rules.Rain = 0f;
            if (!TryComp<WeatherComponent>(map, out var weather) ||
                TryComp<CEZMapComponent>(map, out var level) && level.Depth < 0)
                continue;

            foreach (var (id, data) in weather.Weather)
            {
                if (rules.RainStrength.TryGetValue(id, out var strength))
                    rules.Rain = MathF.Max(rules.Rain, strength * _weather.GetPercent(data, map));
            }

            raining |= rules.Rain > 0f;
        }

        if (!raining)
            return;

        var puddles = EntityQueryEnumerator<PuddleComponent, TransformComponent>();
        while (puddles.MoveNext(out var uid, out var puddle, out var xform))
        {
            var wash = FixedPoint2.New(GetRain(xform));
            if (wash <= 0 || !_solutions.ResolveSolution(uid, puddle.SolutionName, ref puddle.Solution, out var solution) ||
                solution.Volume <= 0)
                continue;

            solution.RemoveSolution(wash);
            _solutions.UpdateChemicals(puddle.Solution.Value, needsReactionsProcessing: false);
        }
    }

    public float GetRain(TransformComponent xform)
    {
        if (!TryComp<CrocusFireComponent>(xform.MapUid, out var rules) || rules.Rain <= 0f ||
            xform.GridUid is not { } grid || xform.ParentUid != grid || !TryComp<MapGridComponent>(grid, out var mapGrid) ||
            HasComp<ImplicitRoofComponent>(grid))
            return 0f;

        var tile = _map.GetTileRef((grid, mapGrid), xform.Coordinates);
        return _weather.CanWeatherAffect(grid, mapGrid, tile) ? rules.Rain : 0f;
    }
}
