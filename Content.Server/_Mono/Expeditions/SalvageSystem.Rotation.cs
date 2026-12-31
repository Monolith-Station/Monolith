using System.Threading.Tasks;
using Content.Server._Mono.Expeditions;
using Content.Shared._Mono.Expeditions;
using Content.Shared.GameTicking;
using Robust.Shared.Map.Components;
using Robust.Shared.Random;

namespace Content.Server.Salvage;

public sealed partial class SalvageSystem
{
    private EntityUid? _preparingDistrict;
    private Task? _districtGeneration;
    private DistrictRaidDunGen? _pendingRaid;
    private DistrictBiome? _pendingBiome;
    private int _radiusBonus;

    internal DistrictRaidDunGen? PreparedRaid(EntityUid map) => map == _preparingDistrict ? _pendingRaid : null;
    internal DistrictBiome? PreparedBiome(EntityUid map) => map == _preparingDistrict ? _pendingBiome : null;

    private void ResetDistricts(RoundRestartCleanupEvent ev)
    {
        _district = null;
        _preparingDistrict = null;
        _districtGeneration = null;
        _pendingRaid = null;
        _pendingBiome = null;
        _districtFlights.Clear();
        _districtEarnings.Clear();
        _retiredDistricts.Clear();
        _districtChildren.Clear();
        _districtCleanupOffset = 0;
        _nextDistrictCheck = TimeSpan.Zero;
        _nextDistrictOpening = TimeSpan.Zero;
        _lastDistrictArrivals = 0;
        _previousOrders = default;
        _radiusBonus = 0;
    }

    internal int DistrictRadius(EntityUid map, int radius)
    {
        return map == _preparingDistrict ? Math.Min(300, radius + _radiusBonus) : radius;
    }

    internal void RotateDistrict(DistrictRotationRuleComponent rule)
    {
        if (_preparingDistrict is { } pending)
        {
            if (_districtGeneration is not { IsCompleted: true } task)
                return;

            if (!task.IsCompletedSuccessfully || !TryComp<SharedDistrictComponent>(pending, out var ready) ||
                TerminatingOrDeleted(pending) || EntityManager.IsQueuedForDeletion(pending))
            {
                Log.Error($"Shared district generation failed on {pending}: {task.Exception}");
                DiscardPreparation(rule);
                return;
            }

            if (_district != null || _timing.CurTime < _nextDistrictOpening)
                return;

            _preparingDistrict = null;
            _districtGeneration = null;
            if (_pendingRaid != null && rule.Raids.Count > 0)
                rule.NextRaid = (rule.NextRaid + 1) % rule.Raids.Count;
            _pendingRaid = null;
            _pendingBiome = null;
            rule.NextBiome = (rule.NextBiome + 1) % rule.Biomes.Count;
            _mapSystem.SetPaused(pending, false);
            StartDistrict(pending, ready);
            return;
        }

        if (!_mapSystem.TryGetMap(_gameTicker.DefaultMap, out var home) || TerminatingOrDeleted(home.Value))
            return;

        if (_nextDistrictOpening - _timing.CurTime > rule.PrepareAhead)
            return;

        var parties = _lastDistrictArrivals;
        if (TryComp<SharedDistrictComponent>(_district, out var active))
        {
            if (active.Deadline - _timing.CurTime > rule.PrepareAhead)
                return;
            parties = active.Arrivals.Count;
        }

        var maps = AllEntityQuery<SharedDistrictComponent>();
        var count = 0;
        while (maps.MoveNext(out _))
            count++;
        if (count >= rule.MapLimit)
            return;

        try
        {
            var config = _prototypeManager.Index(rule.District);
            if (config.Layers is not [SharedDistrictDunGen])
                throw new InvalidOperationException($"{rule.District} isn't a shared district");

            _pendingRaid = null;
            if (rule.Raids.Count > 0)
            {
                var raid = rule.Raids[rule.NextRaid % rule.Raids.Count];
                if (_prototypeManager.Index(raid).Layers is not [DistrictRaidDunGen layout])
                    throw new InvalidOperationException($"{raid} isn't a district raid");
                _pendingRaid = layout;
            }

            if (rule.Biomes.Count == 0)
                throw new InvalidOperationException($"No biomes for {rule.District}");
            rule.NextBiome ??= _random.Next(rule.Biomes.Count);
            _pendingBiome = rule.Biomes[rule.NextBiome.Value % rule.Biomes.Count];
            var seed = _random.Next();
            var map = _mapSystem.CreateMap(out var id, runMapInit: false);
            _preparingDistrict = map;
            _radiusBonus = Math.Clamp(parties - 1, 0, 4) * Math.Clamp(rule.RadiusPerParty, 0, 25);
            _biome.EnsurePlanet(map, _prototypeManager.Index(_pendingBiome.Template), seed);
            _mapSystem.InitializeMap(id, unpause: false);
            _districtGeneration = _dungeon.GenerateDungeonAsync(config, config.ID, map,
                Comp<MapGridComponent>(map), Vector2i.Zero, seed);
        }
        catch (Exception e)
        {
            Log.Error($"Couldn't prepare shared district: {e}");
            DiscardPreparation(rule);
        }
    }

    private void DiscardPreparation(DistrictRotationRuleComponent rule)
    {
        if (_preparingDistrict is { } map && !TerminatingOrDeleted(map) && !EntityManager.IsQueuedForDeletion(map))
        {
            if (_districtGeneration is { IsCompleted: true })
                RetireDistrict(map);
            else
                QueueDel(map);
        }
        _preparingDistrict = null;
        _districtGeneration = null;
        _pendingRaid = null;
        _pendingBiome = null;
        rule.NextCheck = _timing.CurTime + rule.RetryDelay;
    }
}
