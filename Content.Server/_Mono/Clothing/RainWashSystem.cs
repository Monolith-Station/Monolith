using Content.Server.Weather;
using Content.Shared._Goob.Footprints;
using Content.Shared._Mono.Clothing;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Fluids.Components;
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
    [Dependency] private WeatherSystem _weather = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private ShotSplatterSystem _splatter = default!;

    private TimeSpan _next;
    private Dictionary<EntityUid, (WeatherData Data, int Amount)> _rain = new();
    private Queue<EntityUid> _pending = new();

    public override void Update(float frameTime)
    {
        if (_pending.Count == 0)
        {
            if (_timing.CurTime < _next)
                return;

            _next = _timing.CurTime + TimeSpan.FromSeconds(5);
            _rain.Clear();
            var maps = EntityQueryEnumerator<WeatherComponent>();
            while (maps.MoveNext(out var uid, out var weather))
            {
                foreach (var (id, data) in weather.Weather)
                {
                    if (data.State == WeatherState.Running && _prototypes.TryIndex(id, out var proto) && proto.BloodWash > 0)
                        _rain[uid] = (data, proto.BloodWash);
                }
            }
            if (_rain.Count == 0)
                return;

            Collect<PuddleComponent>();
            Collect<FootprintComponent>();
            Collect<DrySplatterComponent>();
            Collect<WallRunoffComponent>();
        }

        for (var i = 0; i < 24 && _pending.TryDequeue(out var uid); i++)
            Wash(uid);
    }

    private void Collect<T>() where T : Component
    {
        var query = EntityQueryEnumerator<T, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.MapUid is { } map && _rain.ContainsKey(map))
                _pending.Enqueue(uid);
        }
    }

    private void Wash(EntityUid uid)
    {
        if (TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid))
            return;

        var xform = Transform(uid);
        if (xform.MapUid is not { } map ||
            !_rain.TryGetValue(map, out var rain) || rain.Data.State != WeatherState.Running ||
            rain.Data.EndTime <= _timing.CurTime || xform.GridUid is not { } grid ||
            xform.ParentUid != grid || !TryComp<MapGridComponent>(grid, out var tiles))
            return;

        if (TryComp<WallRunoffComponent>(uid, out var wall))
        {
            for (var i = wall.Faces.Count - 1; i >= 0; i--)
            {
                var face = wall.Faces[i];
                if (face.Grid == grid && _weather.CanWeatherAffect(grid, tiles, _map.GetTileRef(grid, tiles, face.Tile)))
                    _splatter.RemoveFace(wall, face);
            }
            return;
        }

        var tile = _map.GetTileRef(grid, tiles, xform.Coordinates);
        if (tile.Tile.IsEmpty || !_weather.CanWeatherAffect(grid, tiles, tile))
            return;
        if (HasComp<DrySplatterComponent>(uid))
        {
            QueueDel(uid);
            return;
        }

        var name = TryComp<PuddleComponent>(uid, out var puddle) ? puddle.SolutionName : FootprintComponent.SolutionName;
        if (!_solutions.TryGetSolution(uid, name, out var source, out var liquid))
            return;

        FixedPoint2 remaining = rain.Amount;
        var bloodLeft = false;
        for (var i = liquid.Contents.Count - 1; i >= 0; i--)
        {
            var (reagent, quantity) = liquid.Contents[i];
            if (!_prototypes.Index<ReagentPrototype>(reagent.Prototype).WashableBlood)
                continue;

            var removed = liquid.RemoveReagent(reagent, remaining);
            remaining -= removed;
            bloodLeft |= removed < quantity;
        }
        if (remaining == rain.Amount)
            return;
        if (!bloodLeft && puddle != null)
            RemComp<ShotSplatterComponent>(uid);
        _solutions.UpdateChemicals(source.Value);
    }
}
