using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.Monitor.Components;
using Content.Shared._CE.ZLevels.Roof;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Robust.Shared.Map.Components;

namespace Content.Server.Atmos.EntitySystems;

public sealed partial class AtmosphereSystem
{
    [Dependency] private EntityQuery<PlanetAtmosphereComponent> _planetQuery;
    [Dependency] private CESharedZLevelsRoofSystem _zRoofs = default!;

    private const int OutdoorRadius = 3;
    private readonly HashSet<Vector2i> _outdoorFront = new();
    private readonly List<TileAtmosphere> _retiredAir = new();

    private void InitializePlanetAtmosphere()
    {
        SubscribeLocalEvent<CEZLevelRoofComponent, ComponentInit>(OnPlanetRoofInit);
        SubscribeLocalEvent<PlanetAtmosphereComponent, RoofChangedEvent>(OnRoofChanged);
        SubscribeLocalEvent<GridAtmosphereComponent, ComponentShutdown>(OnPlanetGridShutdown);
    }

    private void InitializePlanetGrid(EntityUid uid)
    {
        if (HasComp<MapComponent>(uid) && HasComp<CEZLevelRoofComponent>(uid))
            EnsureComp<PlanetAtmosphereComponent>(uid).LastDispersion = _gameTiming.CurTime;
    }

    private void OnPlanetGridShutdown(Entity<GridAtmosphereComponent> ent, ref ComponentShutdown args)
    {
        if (!TerminatingOrDeleted(ent.Owner) && _planetQuery.HasComp(ent.Owner))
            RemComp<PlanetAtmosphereComponent>(ent.Owner);
    }

    private void RefreshPlanetMonitor(EntityUid device)
    {
        // An outdoor tile can return to the map mixture between device updates.
        if (TryComp<AtmosMonitorComponent>(device, out var monitor) && !monitor.MonitorsPipeNet)
            monitor.TileGas = GetContainingMixture(device, true);
    }

    private void OnPlanetRoofInit(Entity<CEZLevelRoofComponent> ent, ref ComponentInit args)
    {
        if (HasComp<MapComponent>(ent) && HasComp<MapGridComponent>(ent))
            EnsureComp<GridAtmosphereComponent>(ent);
    }

    private void OnRoofChanged(Entity<PlanetAtmosphereComponent> ent, ref RoofChangedEvent args)
    {
        if (args.Index is { } index)
            InvalidateTile(ent.Owner, index);
        else
            InvalidateAllTiles(ent.Owner);
    }

    // Glass ceilings block weather without casting a shadow.
    internal bool IsRoofed(EntityUid uid, Vector2i index) =>
        TryComp<RoofComponent>(uid, out var roof) && SharedRoofSystem.HasRoofFlag(roof, index) ||
        _zRoofs.IsWeatherBlocked(uid, index);

    private void InvalidateTile(EntityUid uid, GridAtmosphereComponent atmos, Vector2i index, bool planetary)
    {
        if (!planetary || atmos.Tiles.ContainsKey(index) || IsRoofed(uid, index))
            atmos.InvalidatedCoords.Add(index);
    }

    private bool TryInvalidateRoofedTiles(EntityUid uid, MapGridComponent grid, GridAtmosphereComponent atmos)
    {
        if (!_planetQuery.HasComp(uid))
            return false;

        if (TryComp<RoofComponent>(uid, out var roof))
        {
            Add(roof.Data);
            Add(roof.ZLevelData);
        }
        if (TryComp<CEZLevelRoofComponent>(uid, out var level))
            Add(level.WeatherData);

        return true;

        void Add(Dictionary<Vector2i, ulong> chunks)
        {
            const int size = RoofComponent.ChunkSize;
            foreach (var (chunk, bits) in chunks)
            for (var mask = bits; mask != 0; mask &= mask - 1)
            {
                var bit = BitOperations.TrailingZeroCount(mask);
                var index = chunk * size + new Vector2i(bit % size, bit / size);
                if (_map.TryGetTile(grid, index, out var tile) && !tile.IsEmpty)
                    atmos.InvalidatedCoords.Add(index);
            }
        }
    }

    private void TrackOutdoorTile(EntityUid uid, PlanetAtmosphereComponent? planet, TileAtmosphere tile, bool mapAtmosphere)
    {
        if (planet == null)
            return;

        if (mapAtmosphere || !IsRoofed(uid, tile.GridIndices))
            planet.OutdoorTiles.Add(tile);
        else
            planet.OutdoorTiles.Remove(tile);
    }

    private bool TryFillPlanetAir(GridAtmosphereComponent atmos, TileAtmosphere tile, float volume, GasMixture? ambient)
    {
        if (ambient == null)
            return false;

        tile.Air = new GasMixture(ambient) { Volume = volume };
        AddActiveTile(atmos, tile);
        return true;
    }

    private static void ApplyAmbientPressure(float? ambient, TileAtmosphere?[] tiles, Span<float> pressures)
    {
        if (ambient == null)
            return;

        for (var i = 0; i < tiles.Length; i++)
            if (tiles[i] == null)
                pressures[i] = ambient.Value;
    }

    private bool TryGetAirTile(EntityUid uid, GridAtmosphereComponent atmos, Vector2i index, bool excite,
        [NotNullWhen(true)] out TileAtmosphere? tile)
    {
        if (atmos.Tiles.TryGetValue(index, out tile))
            return true;
        if (!excite || !_planetQuery.TryComp(uid, out var planet) || !TryComp<MapGridComponent>(uid, out var grid) ||
            !_map.TryGetTile(grid, index, out var floor) || floor.IsEmpty)
            return false;

        Entity<GridAtmosphereComponent, GasTileOverlayComponent, MapGridComponent, TransformComponent> ent =
            (uid, atmos, Comp<GasTileOverlayComponent>(uid), grid, Transform(uid));
        tile = GetOrNewTile(uid, atmos, index);
        var map = _mapAtmosQuery.CompOrNull(uid);
        UpdateTileData(ent, map, tile, planet);
        UpdateTileAir(ent, tile, GetVolumeForTiles(grid), map?.Mixture ?? GasMixture.SpaceGas);
        return true;
    }

    private void DisperseOutdoorAir(
        Entity<GridAtmosphereComponent, GasTileOverlayComponent, MapGridComponent, TransformComponent> ent,
        MapAtmosphereComponent? map, PlanetAtmosphereComponent? planet)
    {
        if (planet == null)
            return;

        var atmos = ent.Comp1;
        var outdoors = planet.OutdoorTiles;
        planet.AmbientPressure = map?.Mixture.Pressure ?? 0f;
        var elapsed = (_gameTiming.CurTime - planet.LastDispersion).TotalSeconds;
        planet.LastDispersion = _gameTiming.CurTime;
        if (outdoors.Count == 0)
            return;

        var ambient = map?.Mixture ?? GasMixture.SpaceGas;
        var fraction = 1f - MathF.Pow(0.5f, (float) elapsed / MathF.Max(0.1f, planet.OutdoorHalfLife));
        _outdoorFront.Clear();
        _retiredAir.Clear();
        foreach (var tile in outdoors)
        {
            if (tile.Air is not { Immutable: false } air || IsRoofed(ent.Owner, tile.GridIndices))
                continue;
            if (!ExchangeWithPlanet(air, ambient, fraction) && !tile.Hotspot.Valid)
                continue;

            AddActiveTile(atmos, tile);
            for (var y = -OutdoorRadius; y <= OutdoorRadius; y++)
            {
                var width = OutdoorRadius - Math.Abs(y);
                for (var x = -width; x <= width; x++)
                    _outdoorFront.Add(tile.GridIndices + new Vector2i(x, y));
            }
        }

        foreach (var index in _outdoorFront)
            if (!atmos.Tiles.ContainsKey(index))
                atmos.InvalidatedCoords.Add(index);

        foreach (var tile in outdoors)
        {
            var index = tile.GridIndices;
            if (_outdoorFront.Contains(index) || atmos.InvalidatedCoords.Contains(index) && IsRoofed(ent.Owner, index))
                continue;

            var boundary = false;
            for (var i = 0; i < Atmospherics.Directions; i++)
            {
                var adjacent = index.Offset((AtmosDirection) (1 << i));
                if (atmos.Tiles.TryGetValue(adjacent, out var neighbor) && !outdoors.Contains(neighbor))
                {
                    boundary = true;
                    break;
                }
            }
            if (!boundary)
                _retiredAir.Add(tile);
        }

        foreach (var tile in _retiredAir)
        {
            RemoveActiveTile(atmos, tile);
            atmos.MapTiles.Remove(tile);
            atmos.SuperconductivityTiles.Remove(tile);
            atmos.HighPressureDelta.Remove(tile);
            atmos.HotspotTiles.Remove(tile);
            outdoors.Remove(tile);
            atmos.InvalidatedCoords.Remove(tile.GridIndices);
            atmos.Tiles.Remove(tile.GridIndices);
            for (var i = 0; i < Atmospherics.Directions; i++)
            {
                if (tile.AdjacentTiles[i] is not { } neighbor)
                    continue;
                var opposite = i.ToOppositeIndex();
                neighbor.AdjacentTiles[opposite] = null;
                var direction = (AtmosDirection) (1 << opposite);
                neighbor.AdjacentBits &= ~direction;
                if (neighbor.MonstermosInfo.CurrentTransferDirection == direction)
                    neighbor.MonstermosInfo.CurrentTransferDirection = AtmosDirection.Invalid;
            }
            InvalidateVisuals(ent, tile);
        }
        _retiredAir.Clear();
    }

    private static bool ExchangeWithPlanet(GasMixture air, GasMixture ambient, float fraction)
    {
        var settled = MathF.Abs(air.Temperature - ambient.Temperature) < 0.1f;
        for (var i = 0; i < Atmospherics.TotalNumberOfGases; i++)
        {
            var delta = ambient.Moles[i] - air.Moles[i];
            settled &= MathF.Abs(delta) < 0.001f;
            air.Moles[i] += delta * fraction;
        }
        if (settled)
            air.CopyFrom(ambient);
        else
            air.Temperature += (ambient.Temperature - air.Temperature) * fraction;
        return !settled;
    }
}
