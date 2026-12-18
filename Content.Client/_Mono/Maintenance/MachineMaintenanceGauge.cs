using Content.Shared._Mono.Maintenance;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Maintenance;

public sealed class MaintenanceMeter : Control
{
    private static readonly Color Track = Color.FromHex("#404040");
    private float _level;
    private int _segments;
    private Color _color;

    public void SetLevel(int value, int maximum, int segments, Color color)
    {
        _level = (float) value / maximum;
        _segments = segments;
        _color = color;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        for (var i = 0; i < _segments; i++)
        {
            var left = Width * i / _segments;
            var right = Width * (i + 1) / _segments - 2;
            handle.DrawRect(new UIBox2(left, 0, right, Height), Track);
            if (left < Width * _level)
                handle.DrawRect(new UIBox2(left, 0, Math.Min(right, Width * _level), Height), _color);
        }
    }
}

public sealed class MaintenanceGauge : Control
{
    public static readonly Color Green = Color.FromHex("#81C784");
    public static readonly Color Amber = Color.FromHex("#E4B457");
    public static readonly Color Red = Color.FromHex("#E57373");
    private static readonly Color Track = Color.FromHex("#292929");
    private static readonly Color Tick = Color.FromHex("#969696");
    private static readonly Color Zone = Color.FromHex("#334E32");
    private static readonly Color Trail = Color.FromHex("#BDBDBD");
    private readonly IGameTiming _timing = IoCManager.Resolve<IGameTiming>();

    public MaintenanceSweep? Sweep;

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        const float margin = 8;
        var span = Width - margin * 2;
        var center = Height / 2;
        handle.DrawRect(new UIBox2(margin, 10, Width - margin, Height - 10), Track);
        for (var i = 0; i <= 50; i++)
        {
            var x = margin + span * i / 50;
            var length = i % 5 == 0 ? 12 : 5;
            handle.DrawRect(new UIBox2(x, 10, x + 1, 10 + length), Tick);
            handle.DrawRect(new UIBox2(x, Height - 10 - length, x + 1, Height - 10), Tick);
        }

        handle.DrawRect(new UIBox2(margin, center - 1, Width - margin, center + 1), Tick);
        if (Sweep is not { } sweep)
            return;

        var left = margin + span * (sweep.Target - sweep.HalfWidth);
        var right = margin + span * (sweep.Target + sweep.HalfWidth);
        handle.DrawRect(new UIBox2(left, 10, right, Height - 10), Zone);
        handle.DrawRect(new UIBox2(left, 8, right, Height - 8), Green, false);
        handle.DrawRect(new UIBox2(left, center - 2, right, center + 2), Green);
        var now = _timing.CurTime;
        var marker = margin + span * sweep.Cursor(now, out var movingLeft);
        var active = now >= sweep.Start;
        var color = active ? Color.White : Trail;
        var tail = Math.Clamp(marker + (movingLeft ? 24 : -24), margin, Width - margin);
        handle.DrawRect(new UIBox2(Math.Min(marker, tail), center - 2, Math.Max(marker, tail), center + 2), Trail);
        handle.DrawRect(new UIBox2(marker - 2, 8, marker + 2, Height - 8), color);
        for (var i = 0; i < 7; i++)
        {
            var width = 8 - i;
            handle.DrawRect(new UIBox2(marker - width, 2 + i, marker + width, 3 + i), color);
            handle.DrawRect(new UIBox2(marker - width, Height - 3 - i, marker + width, Height - 2 - i), color);
        }
    }
}
