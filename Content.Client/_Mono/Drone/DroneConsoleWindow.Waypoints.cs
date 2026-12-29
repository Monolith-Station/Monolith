using System.Numerics;
using Content.Shared._Crescent.DroneControl;
using Content.Shared._Mono.Drone;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client._Crescent.DroneControl;

public sealed partial class DroneConsoleWindow
{
    [Dependency] private IUserInterfaceManager _interface = default!;
    [Dependency] private IResourceCache _resources = default!;
    private Font? _waypointFont;
    private Popup? _waypointPopup;
    private Dictionary<NetEntity, NetEntity> _droneGrids = new();
    private Dictionary<NetEntity, List<(DroneWaypoint Point, string Label, string Number)>> _routes = new();

    public Action<DroneOrderType, EntityCoordinates, bool>? OnWaypointOrder;
    public Action<HashSet<NetEntity>>? OnClearOrders;

    private void InitializeWaypoints()
    {
        _waypointFont = new VectorFont(_resources.GetResource<FontResource>("/EngineFonts/NotoSans/NotoSans-Regular.ttf"), 11);
        NavRadar.OnRadarOrderClick += OnOrderClick;
        NavRadar.OnDrawOrders += DrawWaypoints;
        ClearOrdersBtn.OnPressed += _ => OnClearOrders?.Invoke(SelectedDrones);
    }

    private void OnOrderClick(EntityCoordinates coords, bool append)
    {
        _waypointPopup?.Dispose();
        _waypointPopup = null;
        if (SelectedDrones.Count == 0)
            return;

        if (!NavRadar.TryPickOrderGrid(coords, out var grid))
        {
            OnWaypointOrder?.Invoke(DroneOrderType.Move, coords, append);
            return;
        }

        var popup = new Popup();
        _waypointPopup = popup;
        _interface.ModalRoot.AddChild(popup);
        var panel = new PanelContainer { StyleClasses = { "PanelDark" } };
        popup.AddChild(panel);
        var buttons = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical };
        panel.AddChild(buttons);
        var target = new EntityCoordinates(grid, Vector2.Zero);
        foreach (var (order, key) in new[]
                 {
                     (DroneOrderType.Target, append ? "drone-control-queue-attack" : "drone-control-attack"),
                     (DroneOrderType.Follow, append ? "drone-control-queue-follow" : "drone-control-follow"),
                     (DroneOrderType.Move, append ? "drone-control-queue-move" : "drone-control-move"),
                 })
        {
            if (order == DroneOrderType.Target && grid == NavRadar.OrderConsoleGrid)
                continue;

            var button = new Button
            {
                Text = Loc.GetString(key),
                HorizontalExpand = true,
                StyleClasses = { "ButtonSquare" },
            };
            buttons.AddChild(button);
            button.OnPressed += _ =>
            {
                popup.Close();
                OnWaypointOrder?.Invoke(order, order == DroneOrderType.Move ? coords : target, append);
            };
        }

        var position = _interface.MousePositionScaled.Position;
        popup.Open(new UIBox2(position, position));
    }

    public void SetWaypoints(DroneWaypointStateMessage state)
    {
        if (state.Waypoints.Count == 0)
        {
            _routes.Remove(state.Drone);
            return;
        }

        var route = new List<(DroneWaypoint, string, string)>(state.Waypoints.Count);
        for (var i = 0; i < state.Waypoints.Count; i++)
        {
            var point = state.Waypoints[i];
            var label = Loc.GetString(point.Order switch
            {
                DroneOrderType.Target => "drone-control-attack",
                DroneOrderType.Follow => "drone-control-follow",
                DroneOrderType.Return => "drone-control-return",
                _ => "drone-control-move",
            });
            route.Add((point, Loc.GetString("drone-control-waypoint-label", ("index", i + 1), ("order", label)), (i + 1).ToString()));
        }

        _routes[state.Drone] = route;
    }

    private void DrawWaypoints(DrawingHandleScreen handle, Matrix3x2 worldToView, MapId map)
    {
        var bounds = new Box2(Vector2.Zero, NavRadar.PixelSize);
        foreach (var (drone, route) in _routes)
        {
            if (!_droneGrids.TryGetValue(drone, out var netGrid))
                continue;

            Vector2? previous = null;
            if (_entity.TryGetEntity(netGrid, out var grid) && _entity.TryGetComponent<TransformComponent>(grid, out var xform) && xform.MapID == map)
                previous = Vector2.Transform(_xform.GetWorldPosition(xform), worldToView);

            var selected = SelectedDrones.Contains(drone);
            var color = Color.FromHex("#D4DFC8").WithAlpha(selected ? 0.95f : 0.45f);
            var stacked = 0;
            for (var i = 0; i < route.Count; i++)
            {
                var (waypoint, label, number) = route[i];
                var coords = waypoint.Coordinates;
                if (!_entity.TryGetEntity(coords.NetEntity, out var parent) || !_entity.EntityExists(parent.Value))
                {
                    if (waypoint.LastKnown is not { } last || !_entity.TryGetEntity(last.NetEntity, out parent))
                    {
                        previous = null;
                        continue;
                    }

                    coords = last;
                }

                var target = _xform.ToMapCoordinates(new EntityCoordinates(parent.Value, coords.Position));
                if (target.MapId != map)
                {
                    previous = null;
                    continue;
                }

                var position = Vector2.Transform(target.Position, worldToView);
                var lockMarker = waypoint.Order is DroneOrderType.Target or DroneOrderType.Follow;
                var radius = (i == 0 ? 5f : 3.5f) * UIScale;
                if (lockMarker)
                {
                    radius = 11f * UIScale;
                    if (_entity.TryGetComponent<MapGridComponent>(parent, out var hull))
                    {
                        var gridToView = _xform.GetWorldMatrix(parent.Value) * worldToView;
                        position = Vector2.Transform(hull.LocalAABB.Center, gridToView);
                        var half = hull.LocalAABB.Size * 0.5f;
                        var x = Vector2.TransformNormal(new Vector2(half.X, 0), gridToView);
                        var y = Vector2.TransformNormal(new Vector2(0, half.Y), gridToView);
                        radius = Math.Max(radius, Math.Max(DiamondExtent(x + y), DiamondExtent(x - y)) + 4f * UIScale);
                    }
                }

                if (previous is { } start && Vector2.DistanceSquared(start, position) < 25f)
                    stacked++;
                else
                {
                    stacked = 0;
                    if (previous is { } lineStart)
                        handle.DrawLine(lineStart, position, color.WithAlpha(i == 0 ? color.A : color.A * 0.65f));
                }
                previous = position;
                if (!bounds.Enlarged(radius).Contains(position))
                    continue;

                if (lockMarker)
                    DrawLockDiamond(handle, position, radius, color.WithAlpha(i == 0 ? color.A : color.A * 0.65f));
                else
                    handle.DrawCircle(position, radius, color, i == 0);
                if (_waypointFont != null)
                    handle.DrawString(_waypointFont, position + new Vector2(radius + 3f, -radius + stacked * 12f * UIScale), selected ? label : number, UIScale, color);
            }
        }
    }

    private static float DiamondExtent(Vector2 point) => MathF.Abs(point.X) + MathF.Abs(point.Y);

    private static void DrawLockDiamond(DrawingHandleScreen handle, Vector2 center, float radius, Color color)
    {
        var x = new Vector2(radius, 0);
        var y = new Vector2(0, radius);
        handle.DrawLine(center - y, center + x, color);
        handle.DrawLine(center + x, center + y, color);
        handle.DrawLine(center + y, center - x, color);
        handle.DrawLine(center - x, center - y, color);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _waypointPopup?.Dispose();
        base.Dispose(disposing);
    }
}
