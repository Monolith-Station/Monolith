using System.Numerics;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client.Shuttles.UI;

public partial class ShuttleNavControl
{
    public Action<EntityCoordinates, bool>? OnRadarOrderClick;
    public Action<DrawingHandleScreen, Matrix3x2, MapId>? OnDrawOrders;

    private const float OrderClickSlopSquared = 25f;
    private BoundKeyFunction? _radarOrderButton;
    private Vector2 _radarOrderPress;
    private bool _radarOrderDragged;
    private bool _radarOrderAppend;

    private bool BeginOrderClick(GUIBoundKeyEventArgs args)
    {
        if (OnRadarOrderClick == null || args.Function != EngineKeyFunctions.UseSecondary)
            return false;

        _radarOrderButton = args.Function;
        _radarOrderPress = args.RelativePosition;
        _radarOrderDragged = false;
        _radarOrderAppend = IoCManager.Resolve<IInputManager>().IsKeyDown(Keyboard.Key.Shift);
        args.Handle();
        return true;
    }

    private bool EndOrderClick(GUIBoundKeyEventArgs args)
    {
        if (OnRadarOrderClick == null || _radarOrderButton != args.Function)
            return false;

        _radarOrderButton = null;
        args.Handle();
        if (_radarOrderDragged || !_isMouseInside || Vector2.DistanceSquared(_radarOrderPress, args.RelativePosition) > OrderClickSlopSquared)
            return true;

        var coords = GetMouseEntityCoordinates(args.RelativePosition);
        if (coords.IsValid(EntManager))
            OnRadarOrderClick(coords, _radarOrderAppend);
        return true;
    }

    public EntityUid? OrderConsoleGrid => _consoleEntity is { } console && EntManager.TryGetComponent<TransformComponent>(console, out var xform)
        ? xform.GridUid
        : null;

    public bool TryPickOrderGrid(EntityCoordinates coordinates, out EntityUid grid)
    {
        var picked = EntityUid.Invalid;
        var mapPos = _transform.ToMapCoordinates(coordinates);
        var slop = MinimapScale > 0f ? 8f * UIScale / MinimapScale : 0f;
        var best = float.MaxValue;
        var ourGrid = OrderConsoleGrid;
        if (ourGrid is { } own && EntManager.TryGetComponent<MapGridComponent>(own, out var ownMapGrid))
            Consider(own, ownMapGrid, ownMapGrid.LocalAABB.Center, _transform.GetWorldMatrix(own));
        foreach (var (target, body, _, toWorld, _, _, _, _) in _contacts)
        {
            if (target.Owner != ourGrid)
                Consider(target, target.Comp, body.LocalCenter, toWorld);
        }

        grid = picked;
        return grid.IsValid();

        void Consider(EntityUid candidate, MapGridComponent target, Vector2 center, Matrix3x2 toWorld)
        {
            if (EntManager.HasComponent<MapComponent>(candidate) || !Matrix3x2.Invert(toWorld, out var inverse))
                return;

            var local = Vector2.Transform(mapPos.Position, inverse);
            if (!target.LocalAABB.Enlarged(slop).Contains(local))
                return;

            var distance = Vector2.DistanceSquared(center, local);
            if (distance >= best)
                return;

            best = distance;
            picked = candidate;
        }
    }
}
