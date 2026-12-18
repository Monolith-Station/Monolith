using System.Numerics;
using Content.Client.Explosion;
using Content.Shared._Mono.Radar;
using Content.Shared.Explosion.Components;
using Robust.Client.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;

namespace Content.Client.Shuttles.UI;

public partial class ShuttleNavControl
{
    private sealed class Echo
    {
        public GameTick Build;
        public Vector2[] Outline = [];
        public Matrix3x2 World;
        public TimeSpan Seen;
        public Color Color;
    }

    private sealed class Flash
    {
        public RadarHullHit Hit;
        public GameTick Build;
        public float Radius;
        public List<Vector2> Lines = new();
    }

    private List<Flash> _flashes = new();
    private Dictionary<EntityUid, Echo> _echoes = new();
    private Dictionary<NetEntity, (Vector2 Point, TimeSpan Seen)> _missileTracks = new();
    private (MapId Map, EntityUid? Grid, EntityUid? Console) _radarContext;

    private void BeginRadarFrame(MapId map, EntityUid? grid)
    {
        var context = (map, grid, _consoleEntity);
        if (context == _radarContext)
            return;
        _radarContext = context;
        _echoes.Clear();
        _missileTracks.Clear();
    }

    private static bool ShieldGap(int sector, float strain, float phase)
    {
        var wave = MathF.Sin(sector * 2.4f + phase) + 0.6f * MathF.Sin(sector * 4.7f - phase * 1.6f);
        return wave > 1.6f - 1.82f * strain;
    }

    private void RememberOutline(EntityUid grid, Matrix3x2 world, Color color)
    {
        if (_consoleEntity == null || !GridData.TryGetValue(grid, out var data))
            return;
        var count = data.Vertices.Count - data.EdgeIndex;
        if (count is <= 0 or > 4096)
        {
            _echoes.Remove(grid);
            return;
        }
        if (!_echoes.TryGetValue(grid, out var echo))
        {
            if (_echoes.Count >= 64)
                return;
            _echoes.Add(grid, echo = new Echo());
        }
        if (echo.Build != data.LastBuild || echo.Outline.Length != count)
        {
            if (echo.Outline.Length != count)
                echo.Outline = new Vector2[count];
            data.Vertices.CopyTo(data.EdgeIndex, echo.Outline, 0, count);
            echo.Build = data.LastBuild;
        }
        echo.World = world;
        echo.Color = color;
        echo.Seen = _blips.Now;
    }

    private void DrawRadarReturns(DrawingHandleScreen handle, Matrix3x2 view, MapId map, EntityUid? own, float range)
    {
        var now = _blips.Now;
        foreach (var (grid, echo) in _echoes)
        {
            var life = (float) (now - echo.Seen).TotalSeconds / 2.5f;
            if (life >= 1f || life < 0f)
            {
                _echoes.Remove(grid);
                continue;
            }
            if (_visibleGridsSet.Contains(grid))
                continue;
            var transform = echo.World * view;
            var color = echo.Color.WithAlpha(0.48f * (1f - life));
            for (var i = 0; i < echo.Outline.Length; i += 2)
                DrawDashes(handle, Vector2.Transform(echo.Outline[i], transform), Vector2.Transform(echo.Outline[i + 1], transform), color);
        }

        if (_coordinates is not { } coordinates)
            return;
        var origin = _transform.ToMapCoordinates(coordinates).Position;
        var blasts = EntManager.EntityQueryEnumerator<ExplosionVisualsComponent, ExplosionVisualsTexturesComponent>();
        while (blasts.MoveNext(out var blast, out var textures))
        {
            var age = (float) (now - textures.FrontStart).TotalSeconds;
            var life = age / Math.Clamp(0.55f + textures.Radius * 0.025f, 0.6f, 1f);
            if (life is < 0f or >= 1f || blast.Epicenter.MapId != map ||
                Vector2.DistanceSquared(origin, blast.Epicenter.Position) > range * range)
                continue;
            var center = Vector2.Transform(blast.Epicenter.Position, view);
            var radius = MathF.Max(7f * UIScale, textures.Radius * MinimapScale);
            if (center.X < -radius || center.X > PixelSize.X + radius || center.Y < -radius || center.Y > PixelSize.Y + radius)
                continue;
            if (!BlastVisible(blast, own))
                continue;
            var color = textures.FireColor == Color.Blue ? Color.SkyBlue : textures.FireColor == Color.Green ? Color.YellowGreen : Color.Orange;
            DrawBlast(handle, center, radius, life, color);
        }
    }

    private bool BlastVisible(ExplosionVisualsComponent blast, EntityUid? own)
    {
        foreach (var (grid, rings) in blast.Tiles)
        {
            if (rings.ContainsKey(0))
                return grid == own || _visibleGridsSet.Contains(grid) || grid == Maps.GetMapOrInvalid(blast.Epicenter.MapId);
        }
        return blast.SpaceTiles?.ContainsKey(0) == true;
    }

    private void DrawHullHits(DrawingHandleScreen handle, Matrix3x2 view, EntityUid? own)
    {
        var now = _blips.Now;
        var hits = _blips.HullHits;
        for (var i = 0; i < hits.Count; i++)
        {
            var hit = hits[i];
            var life = (float) (now - hit.Time).TotalSeconds;
            if (life is < 0f or >= 1f || !EntManager.TryGetEntity(hit.Grid, out var grid) ||
                grid != own && !_visibleGridsSet.Contains(grid.Value) || !GridData.TryGetValue(grid.Value, out var data))
                continue;
            while (_flashes.Count <= i)
                _flashes.Add(new Flash());
            DrawHullHit(handle, hit, data, _transform.GetWorldMatrix(grid.Value) * view, life, _flashes[i]);
        }
        FlushBlips(handle);
    }

    private void AddStroke(DrawingHandleScreen handle, Vector2 start, Vector2 end, float width, Color color)
    {
        var delta = end - start;
        var length = delta.Length();
        if (length < 0.001f)
            return;
        var normal = new Vector2(-delta.Y, delta.X) * (0.5f * width / length);
        var points = _shapePoints.AsSpan(0, 4);
        points[0] = start - normal;
        points[1] = start + normal;
        points[2] = end + normal;
        points[3] = end - normal;
        AddBlip(handle, points, color);
    }

    private static void ClipHull(Flash flash, RadarHullHit hit, GridDrawData data, float radius)
    {
        flash.Lines.Clear();
        flash.Hit = hit;
        flash.Build = data.LastBuild;
        flash.Radius = radius;
        var center = hit.Position;
        var vertices = data.Vertices;
        for (var i = data.EdgeIndex; i < vertices.Count; i += 2)
        {
            var a = vertices[i];
            var b = vertices[i + 1];
            if (MathF.Min(a.X, b.X) > center.X + radius || MathF.Max(a.X, b.X) < center.X - radius ||
                MathF.Min(a.Y, b.Y) > center.Y + radius || MathF.Max(a.Y, b.Y) < center.Y - radius)
                continue;
            var edge = b - a;
            var length = edge.Length();
            if (length < 0.001f)
                continue;
            var axis = edge / length;
            var along = Vector2.Dot(center - a, axis);
            var depth = Vector2Helpers.Cross(center - a, axis);
            var span = radius * radius - depth * depth;
            if (span <= 0f)
                continue;
            var half = MathF.Sqrt(span);
            var left = MathF.Max(0f, along - half);
            var right = MathF.Min(length, along + half);
            if (left < right)
            {
                flash.Lines.Add(a + axis * left);
                flash.Lines.Add(a + axis * right);
            }
        }
    }

    private void DrawHullHit(DrawingHandleScreen handle, RadarHullHit hit, GridDrawData data, Matrix3x2 transform, float life, Flash flash)
    {
        var strength = hit.Strength / 255f;
        var center = Vector2.Transform(hit.Position, transform);
        var radius = MathF.Max(6f * UIScale / MathF.Max(0.001f, MinimapScale), 3.5f + 6f * strength);
        if (flash.Hit != hit || flash.Build != data.LastBuild || flash.Radius != radius)
            ClipHull(flash, hit, data, radius);
        var fade = MathF.Max(0f, life * 2f - 1f);
        var color = Color.InterpolateBetween(new Color(255, 202, 48), Color.DarkOrange, fade).WithAlpha(1f - fade * fade);
        var width = MathF.Max(2f, (2.25f + strength - fade) * UIScale);
        for (var i = 0; i < flash.Lines.Count; i += 2)
            AddStroke(handle, Vector2.Transform(flash.Lines[i], transform), Vector2.Transform(flash.Lines[i + 1], transform), width, color);
        if (hit.PenetrationAngle is not { } angle)
            return;
        var forward = Vector2.TransformNormal(new Angle(angle * MathF.Tau / 256f).ToVec(), transform);
        var scale = MathF.Max(0.001f, forward.Length());
        var trace = forward * MathF.Max(4f + 10f * strength, 7f * UIScale / scale) * MathF.Min(1f, life * 6f);
        var branch = new Vector2(-trace.Y, trace.X) * 0.22f;
        handle.DrawLine(center, center + trace, Color.LightGoldenrodYellow.WithAlpha(1f - life));
        handle.DrawLine(center + trace * 0.28f, center + trace * 0.63f + branch, color);
        handle.DrawLine(center + trace * 0.48f, center + trace * 0.85f - branch, color);
    }

    private void DrawBlast(DrawingHandleScreen handle, Vector2 center, float radius, float life, Color color)
    {
        var expand = 1f - (1f - life) * (1f - life);
        var ring = radius * (0.15f + 0.85f * expand);
        var segments = Math.Clamp((int) (radius * 1.5f), 16, 72);
        var tint = color.WithAlpha(1f - life * life);
        var width = MathF.Max(1f, UIScale * (1.8f - 0.8f * life));
        var last = center + Vector2.UnitX * ring;
        for (var i = 1; i <= segments; i++)
        {
            var dir = new Angle(i * MathF.Tau / segments).ToVec();
            var next = center + dir * ring;
            if (i % 5 != 0)
                AddStroke(handle, last, next, width, tint);
            else if (radius > 6f && i % 10 != 0)
                handle.DrawLine(next, next + dir * ring * (0.34f - 0.25f * life), tint);
            last = next;
        }
    }

    private void DrawMissile(DrawingHandleScreen handle, Matrix3x2 view, EntityUid? own, MissileVectorNetData missile,
        Vector2 point, Angle rotation, Vector2 velocity)
    {
        _missileTracks[missile.Uid] = (point, _blips.Now);
        var start = Vector2.Transform(point, view);
        var heading = rotation - Angle.FromDegrees(90);
        var nose = Vector2.TransformNormal(heading.ToVec() * missile.Range, view);
        handle.DrawLine(start, start + nose * 0.5f, Color.CadetBlue);
        if (missile.ScanArc > 0)
        {
            Angle arc = missile.ScanArc * 0.5;
            var color = Color.Crimson.WithAlpha(0.48f);
            handle.DrawLine(start, start + arc.RotateVec(nose), color);
            handle.DrawLine(start, start + (-arc).RotateVec(nose), color);
        }
        if (own is not { } grid || !EntManager.TryGetComponent(grid, out PhysicsComponent? body) ||
            !EntManager.TryGetComponent(grid, out MapGridComponent? hull) || !GridData.TryGetValue(grid, out var data))
            return;
        var inverse = _transform.GetInvWorldMatrix(grid);
        var local = Vector2.Transform(point, inverse);
        var relative = Vector2.TransformNormal(velocity - body.LinearVelocity, inverse);
        if (!TryApproach(data, hull.LocalAABB, local, relative, out var seconds))
            return;
        var end = start + Vector2.TransformNormal((velocity - body.LinearVelocity) * seconds, view);
        DrawDashes(handle, start, end, seconds < 1.5f ? Color.OrangeRed : Color.Orange.WithAlpha(0.8f));
    }

    private static bool TryApproach(GridDrawData hull, Box2 bounds, Vector2 point, Vector2 velocity, out float seconds)
    {
        seconds = 4f;
        if (Vector2.Dot(bounds.Center - point, velocity) <= 0f)
            return false;
        var end = point + velocity * seconds;
        if (!bounds.Intersects(new Box2(Vector2.Min(point, end), Vector2.Max(point, end))))
            return false;
        var found = false;
        for (var i = hull.EdgeIndex; i < hull.Vertices.Count; i += 2)
        {
            var edge = hull.Vertices[i + 1] - hull.Vertices[i];
            var det = Vector2Helpers.Cross(velocity, edge);
            if (MathF.Abs(det) < 0.0001f)
                continue;
            var delta = hull.Vertices[i] - point;
            var time = Vector2Helpers.Cross(delta, edge) / det;
            var along = Vector2Helpers.Cross(delta, velocity) / det;
            if (time <= 0f || time > seconds || along is < 0f or > 1f)
                continue;
            seconds = time;
            found = true;
        }
        return found;
    }

    private void DrawMissileBreakups(DrawingHandleScreen handle, Matrix3x2 view)
    {
        var now = _blips.Now;
        foreach (var (uid, track) in _missileTracks)
        {
            if (track.Seen == now)
                continue;
            if (!_blips.TryGetBreakup(uid, out var time) || (now - time).TotalSeconds >= 0.45 || time < track.Seen)
            {
                _missileTracks.Remove(uid);
                continue;
            }
            var life = (float) (now - time).TotalSeconds / 0.45f;
            var center = Vector2.Transform(track.Point, view);
            var color = Color.LightSalmon.WithAlpha(1f - life);
            for (var i = 0; i < 5; i++)
            {
                var direction = new Angle(i * 2.4 + track.Point.X).ToVec() * UIScale;
                var tip = center + direction * (2f + (6f + i) * life);
                handle.DrawLine(tip - direction * 2.5f, tip, color);
            }
        }
    }

    private void DrawDashes(DrawingHandleScreen handle, Vector2 start, Vector2 end, Color color)
    {
        var delta = end - start;
        var count = Math.Clamp((int) MathF.Ceiling(delta.Length() / (7f * UIScale)), 1, 96);
        var step = delta / count;
        for (var i = 0; i < count; i++)
            handle.DrawLine(start + step * i, start + step * (i + 0.58f), color);
    }
}
