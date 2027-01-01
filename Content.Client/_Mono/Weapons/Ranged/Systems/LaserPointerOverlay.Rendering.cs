using System.Numerics;
using System.Runtime.InteropServices;
using Content.Client.Atmos.EntitySystems;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Content.Shared.Chemistry.Components;
using Robust.Client.Graphics;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Client._Goobstation.Weapons.LaserPointer;

public sealed partial class LaserPointerOverlay
{
    private static ProtoId<ShaderPrototype> Unshaded = "unshaded";
    private static ProtoId<ShaderPrototype> Beam = "MonoLaserSight";
    private ShaderInstance _beamShader;
    private Texture _light;
    private UIBox2 _beamProfile = new(31, 10, 33, 54);
    private List<WorldTextureRect> _glows = new(32);
    private SharedMapSystem _maps;
    private EntityQuery<SmokeComponent> _smoke;
    private EntityQuery<OccluderComponent> _occluders;
    private int? _smokeIndex;

    private void DrawSight(DrawingHandleWorld handle, EntityUid? gridUid, Vector2 start, Vector2 end,
        Color color, float pixel)
    {
        var delta = end - start;
        var length = delta.Length();
        if (!float.IsFinite(length) || length < 0.001f || color.A <= 0f)
            return;

        var rotation = new Angle(delta);
        var center = start + delta * 0.5f;
        var beam = Box2.CenteredAround(center, new Vector2(length, 23f * pixel));
        handle.DrawTextureRectRegion(_light, new Box2Rotated(beam, rotation, center), color, _beamProfile);

        if (gridUid is { } grid)
            AddSmokeHaze(grid, start, delta, length, rotation, color, pixel);

        AddGlow(end, new Vector2(16f, 24f) * pixel, Angle.Zero, color.WithAlpha(color.A * 0.1f));
        AddGlow(end, new Vector2(7f, 11f) * pixel, Angle.Zero, color.WithAlpha(color.A * 0.64f));
    }

    private void AddSmokeHaze(EntityUid uid, Vector2 start, Vector2 delta, float length, Angle rotation,
        Color color, float pixel)
    {
        var clouds = _entManager.Count<SmokeComponent>() > 0;
        _entManager.TryGetComponent(uid, out GasTileOverlayComponent? gases);
        if (!clouds && gases is not { Chunks.Count: > 0 })
            return;

        if (!_entManager.TryGetComponent(uid, out MapGridComponent? grid) ||
            !_entManager.TryGetComponent(uid, out TransformComponent? xform))
            return;

        var inverse = _transform.GetInvWorldMatrix(xform);
        var samples = Math.Clamp((int) MathF.Ceiling(2f * length / grid.TileSize), 1, 32);
        var step = delta / samples;
        var localStart = Vector2.Transform(start, inverse) / grid.TileSize;
        var localStep = Vector2.TransformNormal(step, inverse) / grid.TileSize;
        var previous = default(Vector2i);
        var density = 0f;
        for (var i = 0; i < samples; i++)
        {
            var tile = (localStart + localStep * (i + 0.5f)).Floored();
            if (i == 0 || tile != previous)
            {
                density = SmokeDensity((uid, grid), tile, clouds, gases);
                previous = tile;
            }

            if (density <= 0f)
                continue;

            var from = Math.Max(0, i - 2);
            var to = Math.Min(samples, i + 2);
            var center = start + step * ((from + to) * 0.5f);
            var size = new Vector2((to - from) * length / samples, 44f * pixel);
            var alpha = color.A * density * 0.12f * (to - from) / 4f;
            AddGlow(center, size, rotation, color.WithAlpha(alpha));
        }
    }

    private float SmokeDensity(Entity<MapGridComponent> grid, Vector2i tile, bool clouds, GasTileOverlayComponent? gases)
    {
        if (clouds)
        {
            foreach (var uid in _maps.GetAnchoredEntities(grid, tile))
            {
                if (_smoke.HasComp(uid) && _occluders.HasComp(uid))
                    return 1f;
            }
        }

        if (gases == null || !gases.Chunks.TryGetValue(SharedGasTileOverlaySystem.GetGasChunkIndices(tile), out var chunk))
            return 0f;

        var local = tile - chunk.Origin;
        var opacity = chunk.TileData[local.X + local.Y * SharedGasTileOverlaySystem.ChunkSize].Opacity;
        var index = _smokeIndex ??= Array.IndexOf(_entManager.System<GasTileOverlaySystem>().VisibleGasId,
            (int) Gas.Smoke);
        return opacity != null && index >= 0 && index < opacity.Length ? opacity[index] / 255f : 0f;
    }

    private void AddGlow(Vector2 center, Vector2 size, Angle rotation, Color color)
    {
        var quad = new Box2Rotated(Box2.CenteredAround(center, size), rotation, center);
        _glows.Add(new WorldTextureRect(quad, color));
    }

    private void DrawGlows(DrawingHandleWorld handle)
    {
        if (_glows.Count == 0)
            return;

        handle.UseShader(_unshadedShader);
        handle.DrawTextureRects(_light, CollectionsMarshal.AsSpan(_glows));
    }
}
