using System.Numerics;
using Content.Server._CE.ZLevels.Core;
using Content.Server.Parallax;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._FarHorizons.StarSystem;
using Content.Shared._Mono.Testhost;
using Content.Shared.Chasm;
using Content.Shared.Ghost;
using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Physics;
using Content.Shared.Tag;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Server._Mono.Testhost;

public sealed partial class TesthostSystem
{
    [Dependency] private readonly BiomeSystem _biomes = default!;
    [Dependency] private readonly SharedMapSystem _maps = default!;
    [Dependency] private readonly SharedPhysicsSystem _physics = default!;
    [Dependency] private readonly TurfSystem _turf = default!;
    [Dependency] private readonly TagSystem _tags = default!;
    [Dependency] private readonly CEZLevelsSystem _zLevels = default!;

    private TesthostPlanet[] GetPlanets()
    {
        var planets = new List<TesthostPlanet>();
        var query = EntityQueryEnumerator<PlanetBodyComponent, MetaDataComponent>();
        while (query.MoveNext(out var uid, out var planet, out var meta))
        {
            if (!TerminatingOrDeleted(uid) && TryGetSurface(planet, out _))
                planets.Add(new TesthostPlanet(GetNetEntity(uid), meta.EntityName));
        }

        planets.Sort((a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
        return planets.ToArray();
    }

    private bool TryGetSurface(PlanetBodyComponent planet, out Entity<MapComponent> surface)
    {
        surface = default;
        if (planet.SurfaceLoadFailed || TerminatingOrDeleted(planet.SurfaceNetwork)
            || !TryComp<CEZMapNetworkComponent>(planet.SurfaceNetwork, out var network))
            return false;

        var bestPriority = -1;
        var bestDepth = int.MinValue;
        foreach (var (depth, map) in network.ZLevels)
        {
            if (map is not { } uid || TerminatingOrDeleted(uid) || !TryComp<MapComponent>(uid, out var comp)
                || _maps.IsPaused(uid) || HasComp<CEZCloudLayerComponent>(uid))
                continue;

            var priority = HasComp<CEZGroundLayerComponent>(uid) ? 2 : HasComp<BiomeComponent>(uid) ? 1 : 0;
            if (priority == 0 && !_maps.GetAllGrids(comp.MapId).MoveNext())
                continue;
            if (priority < bestPriority || (priority == bestPriority && depth <= bestDepth))
                continue;

            surface = (uid, comp);
            bestPriority = priority;
            bestDepth = depth;
        }

        return surface.Owner.Valid;
    }

    private string JumpToPlanet(EntityUid entity, NetEntity destination)
    {
        if (!TryGetEntity(destination, out var uid) || TerminatingOrDeleted(uid)
            || !TryComp<PlanetBodyComponent>(uid, out var planet) || !TryGetSurface(planet, out var surface))
            return Loc.GetString("testhost-planet-unavailable");

        if (!TryGetLanding(surface, out var landing))
            return Loc.GetString("testhost-no-landing");

        if (HasComp<GhostComponent>(entity))
            _tags.AddTag(entity, "AllowBiomeLoading");

        _buckle.Unbuckle(entity, null);
        _containers.TryRemoveFromContainer(entity, force: true);
        _transform.SetCoordinates(entity, landing);
        if (TryComp<PhysicsComponent>(entity, out var physics))
            _physics.SetLinearVelocity(entity, Vector2.Zero, body: physics);
        if (TryComp<CEZPhysicsComponent>(entity, out var zPhysics))
        {
            _zLevels.SetZPosition((entity, zPhysics), 0);
            _zLevels.SetZVelocity((entity, zPhysics), 0);
        }

        return string.Empty;
    }

    private bool TryGetLanding(Entity<MapComponent> surface, out EntityCoordinates landing)
    {
        if (TryComp<BiomeComponent>(surface, out var biome) && biome.Enabled
            && TryComp<MapGridComponent>(surface, out var terrain))
        {
            for (var radius = 0; radius <= 16; radius++)
            {
                for (var x = -radius; x <= radius; x++)
                for (var y = -radius; y <= radius; y++)
                {
                    if (Math.Max(Math.Abs(x), Math.Abs(y)) != radius)
                        continue;

                    var index = new Vector2i(x, y);
                    if (IsOpenTerrain((surface.Owner, terrain), biome, index))
                    {
                        landing = _maps.GridTileToLocal(surface, terrain, index);
                        return true;
                    }
                }
            }
        }
        else
        {
            foreach (var grid in _maps.GetAllGrids(surface.Comp.MapId))
            foreach (var tile in _maps.GetAllTiles(grid, grid.Comp))
            {
                if (IsOpen(tile, grid.Comp))
                {
                    landing = _maps.GridTileToLocal(grid, grid.Comp, tile.GridIndices);
                    return true;
                }
            }
        }

        landing = default;
        return false;
    }

    private bool IsOpenTerrain(Entity<MapGridComponent> grid, BiomeComponent biome, Vector2i index)
    {
        if (_maps.TryGetTileRef(grid, grid.Comp, index, out var tile) && !tile.Tile.IsEmpty)
            return IsOpen(tile, grid.Comp);

        return !_biomes.HasRecordedTile(biome, index)
            && _biomes.TryGetBiomeTile(grid, grid.Comp, index, out var generated)
            && !generated.Value.IsEmpty && !_turf.IsSpace(generated.Value)
            && !_biomes.TryGetEntity(index, biome.Layers, generated.Value, biome.Seed, grid, out _);
    }

    private bool IsOpen(TileRef tile, MapGridComponent grid)
    {
        if (_turf.IsSpace(tile) || _turf.IsTileBlocked(tile, CollisionGroup.MobMask))
            return false;

        var anchored = _maps.GetAnchoredEntities(tile.GridUid, grid, tile.GridIndices);
        while (anchored.MoveNext(out var entity))
        {
            if (HasComp<ChasmComponent>(entity))
                return false;
        }

        return true;
    }
}
