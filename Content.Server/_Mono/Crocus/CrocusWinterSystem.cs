using Content.Server._NF.CryoSleep;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._Mono.Crocus;
using Content.Shared.Atmos;
using Content.Shared.GameTicking;
using Content.Shared.Inventory;
using Content.Shared.Light.Components;
using Content.Shared.Maps;
using Content.Shared.Movement.Components;
using Content.Shared.Weather;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Crocus;

public sealed partial class CrocusWinterSystem : EntitySystem
{
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedWeatherSystem _weather = default!;
    [Dependency] private TileSystem _tiles = default!;
    [Dependency] private ITileDefinitionManager _definitions = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<CrocusSeasonEvent>(OnSeason);
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnSpawn);
    }

    private void OnSpawn(PlayerSpawnCompleteEvent args)
    {
        if (args.JobId != "CrocusDockworker" || !HasComp<CrocusWinterComponent>(Transform(args.Mob).MapUid))
            return;

        SupplyCoat(args.Mob, _prototypes.Index(CrocusWinterPrototype.Settings).DockworkerCoat);
    }

    private void SupplyCoat(EntityUid mob, EntProtoId coat)
    {
        if (_inventory.TryGetSlotEntity(mob, "outerClothing", out var worn) && MetaData(worn.Value).EntityPrototype?.ID == coat.Id)
            return;

        if (!_inventory.SpawnItemInSlot(mob, "outerClothing", coat.Id, silent: true))
            _inventory.SpawnItemOnEntity(mob, coat);
    }

    private void OnSeason(CrocusSeasonEvent args)
    {
        var settings = _prototypes.Index(CrocusWinterPrototype.Settings);
        var map = args.Map;
        var temperature = args.Winter ? settings.WinterTemperature : settings.NormalTemperature;
        if (TryComp<MapAtmosphereComponent>(map, out var atmosphere) &&
            _atmos.GetTileMixture(null, map, default) is { } current && current.Temperature != temperature)
        {
            var air = new GasMixture(current) { Temperature = temperature };
            air.MarkImmutable();
            _atmos.SetMapGasMixture(map, air, atmosphere);
        }

        if (!args.Winter || !TryComp<MapGridComponent>(map, out var grid))
            return;

        EnsureComp<CrocusWinterComponent>(map);
        var jobs = EntityQueryEnumerator<PlayerJobComponent, TransformComponent>();
        while (jobs.MoveNext(out var mob, out var job, out var xform))
        {
            if (xform.MapUid == map && job.JobPrototype?.Id == "CrocusDockworker")
                SupplyCoat(mob, settings.DockworkerCoat);
        }

        var replacements = new Dictionary<int, ContentTileDefinition>();
        foreach (var (grass, snow) in settings.SnowTiles)
            replacements.Add(_definitions[grass.Id].TileId, (ContentTileDefinition) _definitions[snow.Id]);

        TryComp<RoofComponent>(map, out var roof);
        var changes = new List<(Vector2i, Tile)>();
        foreach (var tile in _maps.GetAllTiles(map, grid))
        {
            var old = tile.Tile;
            if (!replacements.TryGetValue(old.TypeId, out var snow) ||
                !_weather.CanWeatherAffect(map, grid, tile, roof) ||
                HasWater(map, grid, tile.GridIndices))
                continue;

            changes.Add((tile.GridIndices, new Tile(snow.TileId, old.Flags, _tiles.PickVariant(snow), old.RotationMirroring)));
        }

        _maps.SetTiles(map, grid, changes);
    }

    private bool HasWater(EntityUid map, MapGridComponent grid, Vector2i indices)
    {
        foreach (var uid in _maps.GetAnchoredEntities(map, grid, indices))
        {
            if (HasComp<FloorOccluderComponent>(uid))
                return true;
        }

        return false;
    }
}
