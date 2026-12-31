using Robust.Client.Graphics;

namespace Content.Client._Mono.Power;

public sealed class RotorLampGauge : Robust.Client.UserInterface.Controls.Range
{
    private const int LampCount = 24;
    private static Color _housing = Color.FromHex("#100E0C");
    private static Color _unlit = Color.FromHex("#35271C");
    private static Color _lit = Color.FromHex("#DD641B");
    private static Color _core = Color.FromHex("#FFCA68");

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        handle.DrawRect(PixelSizeBox, _housing);
        if (MaxValue <= MinValue)
            return;

        var gap = Math.Max(1, (int) MathF.Round(UIScale));
        var inset = 2 * gap;
        var width = PixelWidth - 2 * inset + gap;
        var height = (PixelHeight - 2 * gap - inset) / 2;
        if (width < LampCount * (gap + 1) || height <= 0)
            return;

        var lit = (int) (GetAsRatio() * LampCount);
        for (var i = 0; i < LampCount; i++)
        {
            var left = inset + i * width / LampCount;
            var right = inset + (i + 1) * width / LampCount - gap;
            for (var row = 0; row < 2; row++)
            {
                var top = gap + row * (height + inset);
                handle.DrawRect(new UIBox2(left, top, right, top + height), i < lit ? _lit : _unlit);
                if (i < lit && right - left > 2 * gap && height > 2 * gap)
                    handle.DrawRect(new UIBox2(left + gap, top + gap, right - gap, top + height - gap), _core);
            }
        }
    }
}
