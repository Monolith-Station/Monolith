using Content.Shared._Mono.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Content.Shared.RCD.Components;
using Content.Shared.Verbs;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Shared.RCD.Systems;

public partial class RCDSystem
{
    [Dependency] private SharedAtmosPipeLayersSystem _pipeLayers = default!;

    private void InitializePipes()
    {
        SubscribeLocalEvent<RCDComponent, GetVerbsEvent<Verb>>(OnPipeLayerVerbs);
    }

    private string LayerLabel(AtmosPipeLayer? layer) => layer is { } value
        ? Loc.GetString("atmos-pipe-layers-component-select-layer", ("layerName", _pipeLayers.GetPipeLayerName(value)))
        : Loc.GetString("rpd-pipe-layer-free");

    private void OnPipeLayerVerbs(Entity<RCDComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        if (!ent.Comp.IsRpd || !args.CanAccess || !args.CanInteract || !args.CanComplexInteract)
            return;

        for (var i = 0; i <= (int)AtmosPipeLayer.Quinary + 1; i++)
        {
            AtmosPipeLayer? layer = i > (int)AtmosPipeLayer.Quinary ? null : (AtmosPipeLayer)i;
            args.Verbs.Add(new Verb
            {
                Category = VerbCategory.Adjust,
                Text = LayerLabel(layer),
                Priority = -i,
                Disabled = ent.Comp.PipeLayer == layer,
                Act = () =>
                {
                    ent.Comp.PipeLayer = layer;
                    Dirty(ent);
                },
            });
        }
    }

    public bool TryGetPipePrototype(RCDComponent component, AtmosPipeLayer layer, out EntProtoId prototype, bool includeFixed = false)
    {
        prototype = default;
        if (!component.IsRpd || component.CachedPrototype is not { Mode: RcdMode.ConstructObject, Prototype: { } id } ||
            !_protoManager.TryIndex<EntityPrototype>(id, out var entity) ||
            !entity.TryComp<AtmosPipeLayersComponent>(out var layers, EntityManager.ComponentFactory))
            return false;

        if (_pipeLayers.TryGetAlternativePrototype(layers, layer, out prototype))
            return true;

        if (!includeFixed)
            return false;

        prototype = entity;
        return true;
    }

    private AtmosPipeLayer GetPipeLayer(RCDComponent component, MapGridData grid)
    {
        if (!component.IsRpd || component.CachedPrototype.Mode != RcdMode.ConstructObject)
            return AtmosPipeLayer.Primary;

        if (component.PipeLayer is { } layer)
            return layer;

        var click = _transform.WithEntityId(grid.Location, grid.GridUid);
        var center = _mapSystem.GridTileToLocal(grid.GridUid, grid.Component, grid.Position);
        return PipeLayerPlacement.FromCursor(click.Position - center.Position);
    }

    private bool CanPlacePipe(RCDDoAfterEvent args, MapGridData grid, EntProtoId prototype)
    {
        var coordinates = _mapSystem.GridTileToLocal(grid.GridUid, grid.Component, grid.Position);
        var ev = new RpdPlacementAttempt(coordinates, prototype, args.Direction.ToAngle());
        RaiseLocalEvent(ref ev);
        if (!ev.Blocked)
            return true;

        _popup.PopupEntity(Loc.GetString("rcd-component-cannot-build-on-occupied-tile-message"), args.User, args.User);
        return false;
    }
}

[ByRefEvent]
public record struct RpdPlacementAttempt(EntityCoordinates Coordinates, EntProtoId Prototype, Angle Rotation)
{
    public bool Blocked;
}
