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
    public Action<EntityCoordinates, bool, bool>? OnRadarOrderClick;
    public Action<DrawingHandleScreen, Matrix3x2, MapId>? OnDrawOrders;

    private const float OrderClickSlopSquared = 25f;
    private BoundKeyFunction? _radarOrderButton;
    private Vector2 _radarOrderPress;
    private bool _radarOrderDragged;
    private bool _radarOrderAppend;

    private bool BeginOrderClick(GUIBoundKeyEventArgs args)
    {
        if (OnRadarOrderClick == null || args.Function != EngineKeyFunctions.UIClick && args.Function != EngineKeyFunctions.UseSecondary)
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
            OnRadarOrderClick(coords, _radarOrderAppend, args.Function == EngineKeyFunctions.UseSecondary);
        return true;
    }

    public bool TryPickOrderGrid(EntityCoordinates coordinates, out EntityUid grid)
    {
        grid = EntityUid.Invalid;
        var mapPos = _transform.ToMapCoordinates(coordinates);
        var slop = MinimapScale > 0f ? 8f * UIScale / MinimapScale : 0f;
        var best = float.MaxValue;
        var ourGrid = _consoleEntity is { } console && EntManager.TryGetComponent<TransformComponent>(console, out var xform)
            ? xform.GridUid
            : null;
        foreach (var (target, body, _, toWorld, _, _, _, _) in _contacts)
        {
            if (target.Owner == ourGrid || EntManager.HasComponent<MapComponent>(target) ||
                !Matrix3x2.Invert(toWorld, out var inverse))
                continue;

            var local = Vector2.Transform(mapPos.Position, inverse);
            if (!target.Comp.LocalAABB.Enlarged(slop).Contains(local))
                continue;

            var distance = Vector2.DistanceSquared(body.LocalCenter, local);
            if (distance >= best)
                continue;

            best = distance;
            grid = target.Owner;
        }

        return grid.IsValid();
    }
}
