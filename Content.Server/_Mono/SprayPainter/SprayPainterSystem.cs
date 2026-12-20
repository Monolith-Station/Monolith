using System.Numerics;
using Content.Server.Administration.Logs;
using Content.Server.Decals;
using Content.Server.Popups;
using Content.Shared.Coordinates.Helpers;
using Content.Shared.Database;
using Content.Shared.Decals;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.SprayPainter.Components;
using Content.Shared.Tiles;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server.SprayPainter;

public sealed partial class SprayPainterSystem
{
    [Dependency] private DecalSystem _decals = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private PopupSystem _popups = default!;
    [Dependency] private IAdminLogManager _logs = default!;

    private void OnPainterInteract(Entity<SprayPainterComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach)
            return;

        if (args.Target is { } target)
        {
            PaintObject(ent, target, args);
            return;
        }

        var painter = ent.Comp;
        var settings = painter.Decals;
        if (!args.ClickLocation.IsValid(EntityManager) || (!settings.Sample && painter.DecalMode == DecalPaintMode.Off))
            return;

        args.Handled = true;
        if (((_transform.GetGrid(args.ClickLocation) is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid))
                && !_map.TryFindGridAt(_transform.ToMapCoordinates(args.ClickLocation), out grid, out mapGrid))
            || _turf.IsSpace(_map.GetTileRef(grid, mapGrid, args.ClickLocation)))
        {
            _popups.PopupEntity(Loc.GetString("mono-spray-decal-floor"), ent, args.User);
            return;
        }

        var center = _transform.WithEntityId(args.ClickLocation, grid);
        if (settings.Snap && !settings.Sample)
            center = center.SnapToGrid(mapGrid);

        var origin = center.Position - new Vector2(0.5f);
        if (settings.Sample)
        {
            SampleColor(ent, args.User, grid, origin);
            return;
        }

        if (Timing.CurTime < painter.NextDecal)
            return;

        if (TryComp<ProtectedGridComponent>(grid, out var protection)
            && (painter.DecalMode == DecalPaintMode.Add ? protection.PreventFloorPlacement : protection.PreventFloorRemoval))
        {
            _popups.PopupEntity(Loc.GetString("mono-spray-protected"), ent, args.User);
            return;
        }

        if (!CheckPaint(ent, args.User, painter.DecalCost))
            return;

        if (painter.DecalMode == DecalPaintMode.Add)
        {
            if (!Proto.TryIndex<DecalPrototype>(settings.Prototype, out var prototype) || !CanPaintDecal(prototype))
                return;

            var decal = new Decal(origin, prototype.ID, settings.Tint, Angle.FromDegrees(settings.Degrees), 0, false)
            {
                AnchorAtCenter = !settings.Snap,
            };
            if (!_decals.TryAddDecal(decal, center, out _))
                return;

            _logs.Add(LogType.CrayonDraw, LogImpact.Low, $"{ToPrettyString(args.User):user} painted {prototype.ID} at {center:targetlocation}");
        }
        else
        {
            var removed = 0;
            foreach (var (id, _) in NearbyDecals(grid, origin, painter.DecalRadius))
            {
                if (_decals.RemoveDecal(grid, id))
                    removed++;
            }

            if (removed == 0)
            {
                _popups.PopupEntity(Loc.GetString("mono-spray-decal-empty"), ent, args.User);
                return;
            }

            _logs.Add(LogType.CrayonDraw, LogImpact.Low, $"{ToPrettyString(args.User):user} removed {removed} markings at {center:targetlocation}");
        }

        Charges.UseCharges(ent, painter.DecalCost);
        painter.NextDecal = Timing.CurTime + painter.DecalDelay;
        Audio.PlayPvs(painter.SpraySound, ent);
    }

    private IEnumerable<(uint Id, Decal Decal)> NearbyDecals(EntityUid grid, Vector2 origin, float radius)
    {
        var extent = new Vector2(radius);
        foreach (var (id, decal) in _decals.GetDecalsIntersecting(grid, new Box2(origin - extent, origin + extent)))
        {
            if (Vector2.DistanceSquared(origin, decal.Coordinates) <= radius * radius
                && Proto.TryIndex<DecalPrototype>(decal.Id, out var prototype) && CanPaintDecal(prototype))
                yield return (id, decal);
        }
    }

    private void SampleColor(Entity<SprayPainterComponent> ent, EntityUid user, EntityUid grid, Vector2 origin)
    {
        Decal? closest = null;
        var best = float.PositiveInfinity;
        uint closestId = 0;
        foreach (var (id, decal) in NearbyDecals(grid, origin, ent.Comp.DecalRadius))
        {
            var distance = Vector2.DistanceSquared(origin, decal.Coordinates);
            if (distance > best || distance == best && closest != null &&
                (decal.ZIndex < closest.ZIndex || decal.ZIndex == closest.ZIndex && id <= closestId))
                continue;

            best = distance;
            closestId = id;
            closest = decal;
        }

        if (closest == null)
        {
            _popups.PopupEntity(Loc.GetString("mono-spray-decal-no-sample"), ent, user);
            return;
        }

        ent.Comp.Decals = ent.Comp.Decals with { Sample = false, Tint = closest.Color };
        DirtyField(ent, ent.Comp, nameof(SprayPainterComponent.Decals));
        _popups.PopupEntity(Loc.GetString("mono-spray-decal-sampled"), ent, user);
    }
}
