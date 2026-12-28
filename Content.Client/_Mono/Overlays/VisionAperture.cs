using System.Numerics;
using Content.Client._White.Overlays;
using Content.Client.Overlays;
using Robust.Client.Graphics;

namespace Content.Client._Mono.Overlays;

internal record struct VisionAperture(float Radius, float Spacing, int Count)
{
    public float Width(float height) => 2f * Radius * height * 0.001f + MathF.Abs(Spacing) * (Count - 1);

    public bool Contains(Vector2 viewOffset, float height)
    {
        var radius = Radius * height * 0.001f;
        for (var i = 0; i < Count; i++)
        {
            var x = viewOffset.X - (i - (Count - 1) * 0.5f) * Spacing;
            if (x * x + viewOffset.Y * viewOffset.Y < radius * radius)
                return true;
        }

        return false;
    }

    public bool Contains(Box2 bounds, Matrix3x2 transform, float height)
    {
        var bl = Vector2.Transform(bounds.BottomLeft, transform);
        var br = Vector2.Transform(bounds.BottomRight, transform);
        var tl = Vector2.Transform(bounds.TopLeft, transform);
        var tr = Vector2.Transform(bounds.TopRight, transform);
        var radius = Radius * height * 0.001f;
        for (var i = 0; i < Count; i++)
        {
            var center = new Vector2((i - (Count - 1) * 0.5f) * Spacing, 0f);
            if (Vector2.DistanceSquared(bl, center) < radius * radius && Vector2.DistanceSquared(br, center) < radius * radius &&
                Vector2.DistanceSquared(tl, center) < radius * radius && Vector2.DistanceSquared(tr, center) < radius * radius)
            {
                return true;
            }
        }

        return false;
    }

    public static VisionAperture? ForHud(IOverlayManager overlays, int height)
    {
        overlays.TryGetOverlay<NightVisionOverlay>(out var nvg);
        var night = nvg?.Aperture;
        if (overlays.TryGetOverlay<ThermalVisionOverlay>(out var thermal) &&
            thermal.TryGetGoggleMask(out var aperture, out _) &&
            (night == null || aperture.Width(height) > night.Value.Width(height)))
        {
            return aperture;
        }

        return night;
    }
}
