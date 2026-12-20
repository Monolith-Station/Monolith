using System.Numerics;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.SlotMachine;

public sealed class SlotMachineReels : Control
{
    private static Color Paper = Color.FromHex("#FFF0CE");
    private static Color Shade = Color.FromHex("#3B211950");
    private static Color Line = Color.FromHex("#C52E21");

    public Texture[] Symbols = [];
    public TimeSpan SpinTime;
    public TimeSpan StopInterval;
    public TimeSpan Remaining;

    private int[] _start = [0, 1, 2];
    private int[] _result = [0, 1, 2];

    public void SetResult(int[] result)
    {
        _start = _result;
        _result = result;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        if (Symbols.Length == 0)
            return;

        var scale = UIScale;
        var pixels = PixelSize;
        var width = pixels.X / 3f;
        var center = MathF.Round(pixels.Y / 2f);
        var inset = MathF.Round(2 * scale);
        var tick = MathF.Round(11 * scale);
        var size = MathF.Floor(MathF.Min(64 * scale, MathF.Min(width - 2 * tick, pixels.Y - 12 * scale)));
        if (size <= 0)
            return;

        var step = size + MathF.Round(8 * scale);
        for (var i = 0; i < 3; i++)
        {
            var left = MathF.Round(width * i);
            var right = MathF.Round(width * (i + 1));
            var x = MathF.Round((left + right - size) / 2);
            var index = GetReelPosition(i);
            var nearest = (int) MathF.Round(index);
            handle.DrawRect(new UIBox2(left + inset, 0, right - inset, pixels.Y), Paper);
            for (var offset = -1; offset <= 1; offset++)
            {
                var symbol = nearest + offset;
                var y = center + (symbol - index) * step;
                var origin = new Vector2(x, MathF.Round(y - size / 2));
                handle.DrawTextureRect(Symbols[(symbol + Symbols.Length) % Symbols.Length],
                    UIBox2.FromDimensions(origin, new Vector2(size)));
            }

            handle.DrawRect(new UIBox2(left + inset, 0, right - inset, center - step / 2), Shade);
            handle.DrawRect(new UIBox2(left + inset, center + step / 2, right - inset, pixels.Y), Shade);
            handle.DrawRect(new UIBox2(left + inset, center - inset, left + tick, center + inset), Line);
            handle.DrawRect(new UIBox2(right - tick, center - inset, right - inset, center + inset), Line);
        }
    }

    private float GetReelPosition(int reel)
    {
        var target = _result[reel];
        var lead = StopInterval * (2 - reel);
        if (Remaining <= lead || SpinTime <= lead)
            return target;

        var fraction = (float) Math.Clamp((Remaining - lead) / (SpinTime - lead), 0, 1);
        var distance = Symbols.Length * (2 + reel) + _start[reel] - target;
        return target + distance * fraction * fraction;
    }
}
