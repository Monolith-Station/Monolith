using System.Numerics;
using System.Runtime.InteropServices;
using Content.Shared._Mono.Detection;
using Content.Shared.Shuttles.Components;
using Robust.Client.Graphics;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Client.Shuttles.UI;

public partial class ShuttleNavControl
{
    private record struct RadarContact(Entity<MapGridComponent> Grid, PhysicsComponent Body, IFFComponent? Iff,
        Matrix3x2 World, Matrix3x2 View, Color Color, bool Detail, bool Label, float Altitude, float Opacity);

    private List<RadarContact> _contacts = new();
    private List<DrawVertexUV2DColor> _blipVertices = new(1024);
    private List<ushort> _blipIndices = new(3072);
    private static Vector2[] _circle = CircleVertices();
    private Vector2[] _shapePoints = new Vector2[64];

    private static Vector2[] CircleVertices()
    {
        var points = new Vector2[64];
        for (var i = 0; i < points.Length; i++)
        {
            var angle = i * MathF.Tau / points.Length;
            points[i] = new Vector2(MathF.Sin(angle), MathF.Cos(angle));
        }
        return points;
    }

    private void AddBlip(DrawingHandleScreen handle, ReadOnlySpan<Vector2> points, Color color)
    {
        if (_blipVertices.Count + points.Length > 4096)
            FlushBlips(handle);
        var start = _blipVertices.Count;
        var linear = Color.FromSrgb(color * handle.Modulate);
        foreach (var point in points)
            _blipVertices.Add(new DrawVertexUV2DColor(point, linear));
        for (var i = 2; i < points.Length; i++)
        {
            _blipIndices.Add((ushort) start);
            _blipIndices.Add((ushort) (start + i - 1));
            _blipIndices.Add((ushort) (start + i));
        }
    }

    private void FlushBlips(DrawingHandleScreen handle)
    {
        if (_blipIndices.Count == 0)
            return;
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White,
            CollectionsMarshal.AsSpan(_blipIndices), CollectionsMarshal.AsSpan(_blipVertices));
        _blipVertices.Clear();
        _blipIndices.Clear();
    }

    private void DrawGridFills(DrawingHandleScreen handle, EntityUid? own, Matrix3x2 view, Vector2 origin)
    {
        _contacts.Clear();
        _visibleGridsSet.Clear();
        var bodies = EntManager.GetEntityQuery<PhysicsComponent>();
        var fixtures = EntManager.GetEntityQuery<FixturesComponent>();
        var labels = EntManager.GetEntityQuery<IFFComponent>();
        var screen = new Box2(Vector2.Zero, PixelSize);
        EntManager.TryGetComponent<RadarConsoleComponent>(_consoleEntity, out var radar);
        foreach (var grid in _grids)
        {
            var uid = grid.Owner;
            if (uid == own || !bodies.TryGetComponent(uid, out var body) || !fixtures.HasComponent(uid))
                continue;
            var altitude = GetRadarAltitude(uid);
            var verticalRange = altitude < 0f ? radar?.IffRangeBelow ?? 1.5f : radar?.IffRangeAbove ?? 1.5f;
            var separation = MathF.Abs(altitude) <= 0.0001f ? 0f
                : verticalRange <= 0f ? 1f
                : Math.Clamp(MathF.Abs(altitude) / verticalRange, 0f, 1f);
            var opacity = 1f - separation * separation * (3f - 2f * separation);
            if (opacity <= 0f)
                continue;
            labels.TryGetComponent(uid, out var iff);
            if (iff != null && !_shuttles.CanDraw(uid, body, iff))
                continue;
            var flags = iff?.Flags ?? IFFFlags.None;
            var hidden = (flags & IFFFlags.HideLabel) != 0;
            var level = _consoleEntity == null ? DetectionLevel.Detected : GetGridDetected(uid);
            if (hidden && level == DetectionLevel.Undetected)
                continue;

            var detailed = level == DetectionLevel.Detected;
            if (detailed)
                _visibleGridsSet.Add(uid);
            var world = _transform.GetWorldMatrix(uid);
            var matrix = world * view;
            var drawHull = detailed && matrix.TransformBox(grid.Comp.LocalAABB).Intersects(screen);
            var drawLabel = (ShowIFF || ShowIFFDetailed || ShowMarkers) && (flags & IFFFlags.HideLabelAlways) == 0 &&
                            (hidden || NfCheckShouldDrawIffRangeCondition(true, origin - Vector2.Transform(body.LocalCenter, world)));
            if (!drawHull && !drawLabel)
                continue;
            var color = hidden && (flags & IFFFlags.AlwaysShowColor) == 0
                ? detailed ? Color.White : Color.Orange
                : _shuttles.GetIFFColor(grid, self: false, iff);
            color = color.WithAlpha(color.A * opacity);
            if (drawHull)
                DrawGrid(handle, matrix, grid, color, 0.01f, true);
            _contacts.Add(new RadarContact(grid, body, iff, world, matrix, color, drawHull, drawLabel, altitude, opacity));
        }
    }
}
