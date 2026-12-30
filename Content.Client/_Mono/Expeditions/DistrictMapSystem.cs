using System.Numerics;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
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
    [Dependency] private CESharedZLevelsSystem _levels = default!;

    private DistrictMapWindow? _window;
    private BaseWindow? _host;
    private DistrictChart? _chart;
    private EntityUid? _owner;
    internal Vector2? Waypoint;
    internal int WaypointDepth;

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

    private DistrictChart? ChartAt(TransformComponent xform, out int depth)
    {
        depth = 0;
        var map = xform.MapUid;
        if (TryComp<CEZMapComponent>(map, out var level) && level.Depth != 0 &&
            _levels.TryMapOffset((map.Value, level), -level.Depth, out var ground))
        {
            map = ground.Owner;
            depth = level.Depth;
        }
        return TryComp<DistrictChartComponent>(map, out var data) ? data.Chart : null;
    }

    public DistrictChart? LocalChart()
    {
        return TryComp<TransformComponent>(_players.LocalEntity, out var xform) &&
            ChartAt(xform, out _) is { } chart && chart.Deadline > _timing.CurTime ? chart : null;
    }

    internal Vector2? Position(out int depth)
    {
        depth = 0;
        if (_owner == null || _players.LocalEntity != _owner || !TryComp<TransformComponent>(_owner, out var xform) ||
            ChartAt(xform, out var floor) is not { } local || local.Deadline != _chart?.Deadline)
            return null;
        depth = floor;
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
