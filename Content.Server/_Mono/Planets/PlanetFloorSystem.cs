using System.Linq;
using Content.Server._CE.ZLevels.Core;
using Content.Server._Mono.Crocus;
using Content.Shared._Mono.Planets;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.Planets;

public sealed partial class PlanetFloorSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MapComponent, CEMapAddedIntoZNetworkEvent>(OnMapAdded);
    }

    private void OnMapAdded(Entity<MapComponent> ent, ref CEMapAddedIntoZNetworkEvent args)
    {
        var network = args.Network;
        var lowest = args.Depth;
        var planet = network.Comp.Components.Values.Any(entry => entry.Component is CrocusFireComponent);
        foreach (var (depth, map) in network.Comp.ZLevels)
        {
            if (map == null)
                continue;
            lowest = Math.Min(lowest, depth);
            planet |= HasComp<PlanetMapComponent>(map) || HasComp<CrocusFireComponent>(map);
        }

        foreach (var (depth, map) in network.Comp.ZLevels)
        {
            if (map is not { } uid)
                continue;
            if (planet && depth == lowest)
                EnsureComp<PlanetFloorComponent>(uid);
            else
                RemComp<PlanetFloorComponent>(uid);
        }
    }
}
