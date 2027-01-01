using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._Goob.Footprints;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Fluids.Components;
using Content.Shared.Light.Components;
using Content.Shared.Weather;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Clothing;

public sealed partial class RainWashSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private SharedWeatherSystem _weather = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private ShotSplatterSystem _splatter = default!;

    private TimeSpan _nextUpdate;
    private Dictionary<EntityUid, float> _rain = new();

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        if (now < _nextUpdate)
            return;

        _nextUpdate = now + TimeSpan.FromSeconds(1);
        _rain.Clear();
        var maps = EntityQueryEnumerator<WeatherComponent>();
        while (maps.MoveNext(out var map, out var weather))
        {
            if (weather.Weather.Count == 0 || TryComp<CEZMapComponent>(map, out var level) && level.Depth < 0)
                continue;

            var rain = 0f;
            foreach (var (id, data) in weather.Weather)
            {
                if (_prototypes.TryIndex(id, out var proto) && proto.RainStrength > 0f)
                    rain = MathF.Max(rain, proto.RainStrength * _weather.GetPercent(data, map));
            }

            if (rain > 0f)
                _rain[map] = rain;
        }

        if (_rain.Count == 0)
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

        var prints = EntityQueryEnumerator<FootprintComponent, TransformComponent>();
        while (prints.MoveNext(out var uid, out _, out var xform))
        {
            var wash = FixedPoint2.New(GetRain(xform));
            if (wash <= 0 || !_solutions.TryGetSolution(uid, FootprintComponent.SolutionName, out var source, out var solution) ||
                solution.Volume <= 0)
                continue;

            solution.RemoveSolution(wash);
            _solutions.UpdateChemicals(source.Value, needsReactionsProcessing: false);
        }

        var floors = EntityQueryEnumerator<DrySplatterComponent, TransformComponent>();
        while (floors.MoveNext(out var uid, out _, out var xform))
        {
            if (GetRain(xform) > 0f)
                QueueDel(uid);
        }

        var walls = EntityQueryEnumerator<WallRunoffComponent, TransformComponent>();
        while (walls.MoveNext(out var uid, out var wall, out var xform))
        {
            for (var i = wall.Faces.Count - 1; i >= 0; i--)
            {
                var face = wall.Faces[i];
                if (face.Grid == xform.GridUid && GetRain(xform, face.Tile) > 0f)
                    _splatter.RemoveFace(wall, face);
            }
            if (wall.Marks.Count == 0)
                _splatter.ClearWall(uid);
        }
    }

    public float GetRain(TransformComponent xform, Vector2i? face = null)
    {
        if (xform.MapUid is not { } map || !_rain.TryGetValue(map, out var rain) ||
            xform.GridUid is not { } grid || xform.ParentUid != grid || !TryComp<MapGridComponent>(grid, out var mapGrid) ||
            HasComp<ImplicitRoofComponent>(grid))
            return 0f;

        var tile = face is { } indices
            ? _map.GetTileRef(grid, mapGrid, indices)
            : _map.GetTileRef((grid, mapGrid), xform.Coordinates);
        return _weather.CanWeatherAffect(grid, mapGrid, tile) ? rain : 0f;
    }
}
