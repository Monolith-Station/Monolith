using System.Numerics;
using Content.Shared._Mono.Expeditions;
using Content.Shared.GameTicking;
using Robust.Client.Player;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Expeditions;

public sealed partial class DistrictMapSystem : EntitySystem
{
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private DistrictMapWindow? _window;
    private BaseWindow? _host;
    private DistrictChart? _chart;
    private EntityUid? _owner;
    internal Vector2? Waypoint;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => Reset());
    }

    public override void Shutdown()
    {
        Reset();
        base.Shutdown();
    }

    public override void FrameUpdate(float frameTime)
    {
        if (_chart == null)
            return;

        var remaining = _chart.Deadline - _timing.CurTime;
        if (remaining <= TimeSpan.Zero || _owner != _players.LocalEntity)
        {
            Reset();
            return;
        }

        if (_window is not { IsOpen: true })
            return;
        if (_host is not { IsOpen: true })
        {
            _window.Close();
            return;
        }

        _window.Refresh((int) Math.Ceiling(remaining.TotalSeconds));
    }

    public DistrictChart? LocalChart()
    {
        if (TryComp<TransformComponent>(_players.LocalEntity, out var xform) &&
            TryComp<DistrictChartComponent>(xform.MapUid, out var map) && map.Chart is { } chart &&
            chart.Deadline > _timing.CurTime)
            return chart;
        return null;
    }

    internal Vector2? Position()
    {
        if (_owner == null || _players.LocalEntity != _owner || !TryComp<TransformComponent>(_owner, out var xform) ||
            !TryComp<DistrictChartComponent>(xform.MapUid, out var map) || map.Chart?.Deadline != _chart?.Deadline)
            return null;
        return _transform.GetWorldPosition(xform);
    }

    public bool ShowCached(BaseWindow host, TimeSpan deadline)
    {
        var chart = LocalChart() ?? (_owner == _players.LocalEntity ? _chart : null);
        if (chart == null || chart.Deadline != deadline || deadline <= _timing.CurTime)
            return false;
        Show(host, chart);
        return true;
    }

    public void Show(BaseWindow host, DistrictChart chart)
    {
        if (!host.IsOpen || chart.Deadline <= _timing.CurTime)
            return;
        if (_chart?.Deadline != chart.Deadline || _owner != _players.LocalEntity)
            Reset();

        _chart = chart;
        _owner = _players.LocalEntity;
        if (_host != host)
        {
            _window?.Close();
            _host = host;
        }
        if (_window == null)
        {
            _window = new DistrictMapWindow(this, chart);
            _window.OnClose += () => _host = null;
        }
        if (_window.IsOpen)
            _window.MoveToFront();
        else
            _window.OpenCentered();
    }

    public void CheckDeadline(BaseWindow host, TimeSpan? deadline)
    {
        if (host == _host && _chart?.Deadline != deadline)
            _host = null;
    }

    private void Reset()
    {
        _window?.Close();
        _window = null;
        _chart = null;
        _owner = null;
        Waypoint = null;
    }
}
