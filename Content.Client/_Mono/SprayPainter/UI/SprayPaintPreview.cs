using System.Numerics;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.SprayPainter.UI;

public sealed class SprayPaintPreview : Control
{
    private List<(Texture Texture, Color Tint)> _layers = new();
    private float _angle;

    public void Clear(int degrees = 0)
    {
        _layers.Clear();
        _angle = -(float) Angle.FromDegrees(degrees).Theta;
    }

    public void AddLayer(Texture texture, Color? tint)
    {
        _layers.Add((texture, tint ?? Color.White));
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        var previous = handle.GetTransform();
        var center = (Vector2) PixelSize / 2;
        handle.SetTransform(Matrix3x2.CreateRotation(_angle) * Matrix3x2.CreateTranslation(center) * previous);
        foreach (var (texture, tint) in _layers)
        {
            var size = (Vector2) texture.Size;
            var scale = Math.Min(center.X / size.X, center.Y / size.Y) * MathF.Sqrt(2);
            var half = size * scale / 2;
            handle.DrawTextureRect(texture, new UIBox2(-half, half), tint);
        }
        handle.SetTransform(previous);
    }
}
