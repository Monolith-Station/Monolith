using Content.Server._CE.ZLevels.Core;
using Content.Server._Mono.Crocus;
using Content.Server._Mono.Grid;
using Content.Server._Mono.Planets;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Parallax;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Gravity;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Maps;
using Content.Shared.Mobs.Components;
using Content.Shared.Parallax;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class DistrictStackComponent : Component
{
    public EntityUid Network;
    public Dictionary<EntityUid, int> Maps = new();
    public CrocusClimateComponent Climate = default!;
}

[RegisterComponent]
public sealed partial class DistrictRockComponent : Component
{
    public EntityUid Basement;
    public Vector2i Tile;
}

public sealed partial class DistrictStackSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private CEZLevelsSystem _levels = default!;
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private SharedLightCycleSystem _lights = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private BiomeSystem _biomes = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DistrictStackComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<DistrictRockComponent, AnchorStateChangedEvent>(OnRockUnanchored);
        SubscribeLocalEvent<DistrictRockComponent, EntityTerminatingEvent>(OnRockDeleted);
        SubscribeLocalEvent<DistrictBedrockComponent, TileChangedEvent>(OnBedrockChanged);
        SubscribeLocalEvent<DistrictSurfaceComponent, TileChangedEvent>(OnSurfaceChanged);
        SubscribeLocalEvent<MobStateComponent, EntParentChangedMessage>(OnArrival);
    }

    private HashSet<(EntityUid Map, Vector2i Tile)> _excavated = new();

    private void OnArrival(Entity<MobStateComponent> ent, ref EntParentChangedMessage args)
    {
        var map = args.Transform.ParentUid;
        if (HasComp<DistrictBedrockComponent>(map))
            _excavated.Add((map, args.Transform.LocalPosition.Floored()));
    }

    private void OnSurfaceChanged(Entity<DistrictSurfaceComponent> ent, ref TileChangedEvent args)
    {
        if (_biomes.UnloadingGrid == ent.Owner || !_levels.TryMapOffset(ent.Owner, -1, out var lower) ||
            !HasComp<DistrictBedrockComponent>(lower) || !TryComp<MapGridComponent>(lower, out var grid))
            return;

        foreach (var change in args.Changes)
        {
            if (change.OldTile.IsEmpty || change.OldTile.TypeId == change.NewTile.TypeId)
                continue;

            if (!change.NewTile.IsEmpty)
            {
                var next = (ContentTileDefinition) _tiles[change.NewTile.TypeId];
                var old = (ContentTileDefinition) _tiles[change.OldTile.TypeId];
                if (next.ID is not ("FloorBedrock" or "FloorPlanetCrocusBedrock") &&
                    (old.BaseTurf != next.ID || !old.CanShovel && !next.CanShovel))
                    continue;
            }

            var tile = change.GridIndices;
            if (_maps.GetTileRef(lower, grid, tile).Tile.IsEmpty)
                _biomes.ExposeBedrock(lower, grid, tile);
        }
    }

    private void OnBedrockChanged(Entity<DistrictBedrockComponent> ent, ref TileChangedEvent args)
    {
        foreach (var change in args.Changes)
        {
            if (change.NewTile.IsEmpty && !change.OldTile.IsEmpty)
                _excavated.Add((ent.Owner, change.GridIndices));
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_excavated.Count == 0)
            return;

        foreach (var (map, tile) in _excavated)
        {
            if (TryComp<MapGridComponent>(map, out var grid))
                _biomes.ExposeBedrock(map, grid, tile, _maps.GetTileRef(map, grid, tile).Tile.IsEmpty);
        }
        _excavated.Clear();
    }

    private void OnRockUnanchored(Entity<DistrictRockComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (!args.Anchored)
            ExposeSeam(ent.Comp);
    }

    private void OnRockDeleted(Entity<DistrictRockComponent> ent, ref EntityTerminatingEvent args)
    {
        ExposeSeam(ent.Comp);
    }

    private void ExposeSeam(DistrictRockComponent rock)
    {
        var map = rock.Basement;
        if (!map.IsValid() || TerminatingOrDeleted(map) || EntityManager.IsQueuedForDeletion(map))
            return;
        rock.Basement = EntityUid.Invalid;
        _excavated.Add((map, rock.Tile));
    }

    internal DistrictStackComponent Create(EntityUid root, DistrictLevels settings)
    {
        if (!_prototypes.Index(settings.Climate).TryComp<CrocusClimateComponent>(out var climate, Factory) ||
            climate.CloudLevel != 4 || HasComp<CEZMapComponent>(root))
            throw new InvalidOperationException($"Invalid district climate or map: {settings.Climate}, {root}");

        if (!float.IsFinite(settings.TileBreakScale) || settings.TileBreakScale < 0)
            throw new ArgumentOutOfRangeException(nameof(settings.TileBreakScale));

        var stack = AddComp<DistrictStackComponent>(root);
        stack.Climate = climate;
        stack.Maps.Add(root, 0);
        var air = _atmos.GetTileMixture(null, root, Vector2i.Zero)!;
        var daylight = Comp<LightCycleComponent>(root);
        var backdrop = Comp<PlanetMapComponent>(root).Parallax;
        EnsureComp<ParallaxComponent>(root).ParallaxVV = backdrop;
        for (var depth = -1; depth <= climate.CloudLevel; depth++)
        {
            if (depth == 0)
                continue;
            var map = _maps.CreateMap(out var id, runMapInit: false);
            stack.Maps.Add(map, depth);
            EnsureComp<MapGridComponent>(map);
            EnsureComp<ParallaxComponent>(map).ParallaxVV = backdrop;
            var gravity = EnsureComp<GravityComponent>(map);
            gravity.Enabled = true;
            gravity.Inherent = true;
            Dirty(map, gravity);
            _atmos.SetMapAtmosphere(map, false, air);
            EnsureComp<RoofComponent>(map);
            EnsureComp<MapLightComponent>(map);
            if (depth < 0)
            {
                EnsureComp<DistrictBedrockComponent>(map);
                EnsureComp<ImplicitRoofComponent>(map);
            }
            else
            {
                var cycle = EnsureComp<LightCycleComponent>(map);
                cycle.InitialOffset = false;
                cycle.Duration = daylight.Duration;
                EnsureComp<SunShadowComponent>(map);
                EnsureComp<SunShadowCycleComponent>(map).Duration = daylight.Duration;
            }
            _maps.InitializeMap(id, unpause: false);
        }

        foreach (var map in stack.Maps.Keys)
            EnsureComp<GridExplosionResistanceComponent>(map).TileBreakScale = settings.TileBreakScale;

        return stack;
    }

    internal void Link(EntityUid root, DistrictStackComponent stack, DistrictChart chart)
    {
        var terrain = AddComp<DistrictSurfaceComponent>(root);
        foreach (var stair in chart.Stairs)
        {
            if (stair.From < 0)
                terrain.Openings.Add(stair.Tile);
        }
        Dirty(root, terrain);

        var network = _levels.CreateMapNetwork();
        stack.Network = network.Owner;
        if (!_levels.TryAddMapsIntoNetwork(network, stack.Maps))
            throw new InvalidOperationException($"Couldn't link district levels on {root}");

        var daylight = Comp<LightCycleComponent>(root);
        foreach (var (map, depth) in stack.Maps)
        {
            if (depth < 0)
                continue;
            var cycle = Comp<LightCycleComponent>(map);
            cycle.MinLightLevel = stack.Climate.MinimumLight;
            cycle.MinLevel = stack.Climate.MinimumColor;
            _lights.SetOffset((map, cycle), daylight.Offset);
        }
    }

    private void OnShutdown(Entity<DistrictStackComponent> ent, ref ComponentShutdown args)
    {
        foreach (var map in ent.Comp.Maps.Keys)
        {
            if (map != ent.Owner && !TerminatingOrDeleted(map))
                QueueDel(map);
        }
        if (ent.Comp.Network.IsValid() && !TerminatingOrDeleted(ent.Comp.Network))
            QueueDel(ent.Comp.Network);
    }
}
