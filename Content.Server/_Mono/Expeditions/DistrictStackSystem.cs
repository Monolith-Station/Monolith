using Content.Server._CE.ZLevels.Core;
using Content.Server._Mono.Crocus;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Parallax;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Gravity;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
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
}

public sealed partial class DistrictStackSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private CEZLevelsSystem _levels = default!;
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private SharedLightCycleSystem _lights = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private BiomeSystem _biomes = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DistrictStackComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<DistrictRockComponent, AnchorStateChangedEvent>(OnRockRemoved);
    }

    private void OnRockRemoved(Entity<DistrictRockComponent> ent, ref AnchorStateChangedEvent args)
    {
        var map = ent.Comp.Basement;
        if (args.Anchored || args.Transform.GridUid != map || !TryComp<MapGridComponent>(map, out var grid))
            return;
        ent.Comp.Basement = EntityUid.Invalid;
        _biomes.ExposeBedrock(map, grid, _maps.LocalToTile(map, grid, args.Transform.Coordinates));
    }

    internal DistrictStackComponent Create(EntityUid root, DistrictLevels settings)
    {
        if (!_prototypes.Index(settings.Climate).TryComp<CrocusClimateComponent>(out var climate, Factory) ||
            climate.CloudLevel != 4 || HasComp<CEZMapComponent>(root))
            throw new InvalidOperationException($"Invalid district climate or map: {settings.Climate}, {root}");

        var stack = AddComp<DistrictStackComponent>(root);
        stack.Climate = climate;
        stack.Maps.Add(root, 0);
        var air = _atmos.GetTileMixture(null, root, Vector2i.Zero)!;
        var daylight = Comp<LightCycleComponent>(root);
        for (var depth = -1; depth <= climate.CloudLevel; depth++)
        {
            if (depth == 0)
                continue;
            var map = _maps.CreateMap(out var id, runMapInit: false);
            stack.Maps.Add(map, depth);
            EnsureComp<MapGridComponent>(map);
            var gravity = EnsureComp<GravityComponent>(map);
            gravity.Enabled = true;
            gravity.Inherent = true;
            Dirty(map, gravity);
            _atmos.SetMapAtmosphere(map, false, air);
            EnsureComp<RoofComponent>(map);
            EnsureComp<MapLightComponent>(map);
            if (depth < 0)
                EnsureComp<ImplicitRoofComponent>(map);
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
