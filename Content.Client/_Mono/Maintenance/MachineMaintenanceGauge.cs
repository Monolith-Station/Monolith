using Content.Shared._Mono.Maintenance;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Maintenance;

public sealed class MaintenanceGauge : Control
{
    public static readonly Color Green = Color.FromHex("#81C784");
    public static readonly Color Amber = Color.FromHex("#E4B457");
    public static readonly Color Red = Color.FromHex("#E57373");
    private static readonly Color Track = Color.FromHex("#292929");
    private static readonly Color Tick = Color.FromHex("#969696");
    private static readonly Color Zone = Color.FromHex("#334E32");
    private readonly IGameTiming _timing = IoCManager.Resolve<IGameTiming>();

    private MachineMaintenanceState? _state;
    private MachineMaintenanceState? _drawn;
    private TimeSpan _sample;
    public bool Pending { get; private set; }
    public bool Ready => !Pending && _drawn?.Sweep is { } sweep && _sample >= sweep.Start;

    public void UpdateState(MachineMaintenanceState state)
    {
        if (_state?.Sweep != state.Sweep)
        {
            Pending = false;
            _drawn = null;
        }
        _state = state;
    }

    public MachineMaintenancePressMessage? Stop()
    {
        if (!Ready || _drawn == null)
            return null;

        Pending = true;
        return new MachineMaintenancePressMessage { Revision = _drawn.Revision, Sample = _sample };
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        if (_state == null)
            return;

        var now = _timing.ServerTime;
        if (Pending && _drawn?.Sweep is { } waiting && now - _sample >= waiting.ResponseTimeout)
            Pending = false;
        if (!Pending)
        {
            _sample = now;
            _drawn = _state;
        }
        if (_drawn is not { } frame)
            return;

        const float margin = 8;
        var span = Width - margin * 2;
        var edge = margin + span * frame.Fill;
        handle.DrawRect(new UIBox2(margin, 7, Width - margin, Height - 7), Track);
        handle.DrawRect(new UIBox2(margin, 7, edge, Height - 7), Zone);
        handle.DrawRect(new UIBox2(margin, 7, edge, Height - 7), Green, false);
        for (var i = 1; i < 20; i++)
        {
            var x = margin + span * i / 20;
            var length = i % 2 == 0 ? 6 : 3;
            handle.DrawRect(new UIBox2(x, 8, x + 1, 8 + length), Tick);
        }

        if (frame.Sweep is not { } sweep)
            return;

        var marker = margin + span * sweep.Cursor(_sample, out _);
        var color = Pending || _sample < sweep.Start ? Amber : Color.White;
        handle.DrawRect(new UIBox2(marker - 3, 9, marker + 3, Height - 9), Track);
        handle.DrawRect(new UIBox2(marker - 1, 2, marker + 1, Height - 2), color);
        handle.DrawRect(new UIBox2(marker - 6, 2, marker + 6, 5), color);
        handle.DrawRect(new UIBox2(marker - 6, Height - 5, marker + 6, Height - 2), color);
    }
}
