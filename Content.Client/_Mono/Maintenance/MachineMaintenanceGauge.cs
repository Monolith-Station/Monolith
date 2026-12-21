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
    public MaintenanceSweep? StoppedSweep;
    public float Stop;
    public TimeSpan HoldUntil;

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
        var now = _timing.CurTime;
        var stopped = now < HoldUntil && StoppedSweep != null;
        if ((stopped ? StoppedSweep : Sweep) is not { } sweep)
            return;

        var left = margin + span * (sweep.Target - sweep.HalfWidth);
        var right = margin + span * (sweep.Target + sweep.HalfWidth);
        handle.DrawRect(new UIBox2(left, 10, right, Height - 10), Zone);
        handle.DrawRect(new UIBox2(left, 8, right, Height - 8), Green, false);
        handle.DrawRect(new UIBox2(left, center - 2, right, center + 2), Green);
        var marker = margin + span * (stopped ? Stop : sweep.Cursor(now, out _));
        var color = stopped ? Amber : now >= sweep.Start ? Color.White : Trail;
        handle.DrawRect(new UIBox2(marker - 3, 6, marker + 3, Height - 6), Track);
        handle.DrawRect(new UIBox2(marker - 1, 3, marker + 1, Height - 3), color);
        handle.DrawRect(new UIBox2(marker - 7, 3, marker + 7, 7), color);
        handle.DrawRect(new UIBox2(marker - 7, Height - 7, marker + 7, Height - 3), color);
    }
}
