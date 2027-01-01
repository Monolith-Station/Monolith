using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._Mono.Power;

public sealed class GovernorSlider : Slider
{
    private static Color _track = Color.FromHex("#131210");
    private static Color _tick = Color.FromHex("#A59D8D");
    private static Color _groove = Color.FromHex("#050504");

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        handle.DrawRect(PixelSizeBox, _track);
        if (Step <= 0 || MaxValue <= MinValue)
            return;

        var steps = (int) MathF.Round((MaxValue - MinValue) / Step);
        var travel = Width - _grabber.DesiredSize.X;
        if (steps <= 0 || travel <= 0)
            return;

        var stroke = Math.Max(1, (int) MathF.Round(UIScale));
        var center = PixelHeight / 2;
        handle.DrawRect(new UIBox2(0, center - stroke, PixelWidth, center + stroke), _groove);
        for (var i = 0; i <= steps; i++)
        {
            var x = MathF.Round((_grabber.DesiredSize.X / 2 + travel * i / steps) * UIScale);
            var length = (i % 3 == 0 ? 6 : 3) * stroke;
            handle.DrawRect(new UIBox2(x, stroke, x + stroke, stroke + length), _tick);
            handle.DrawRect(new UIBox2(x, PixelHeight - stroke - length, x + stroke, PixelHeight - stroke), _tick);
        }
    }
}
