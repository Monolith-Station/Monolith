using System.Numerics;
using Content.Server._Mono.Grid;
using Content.Server._Mono.Projectiles.TargetGuided;
using Content.Server._Mono.Projectiles.TargetSeeking;
using Content.Shared._Mono.Detection;
using Content.Shared._Mono.Radar;
using Content.Shared.GameTicking;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Radar;

public sealed partial class RadarBlipSystem : EntitySystem
{
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private DetectionSystem _detection = default!;
    [Dependency] private IGameTiming _timing = default!;

    private sealed class Report
    {
        public GiveBlipsEvent Data = new([], [], [], [], []);
        public List<EntityUid> Sources = new();
        public List<Vector2> Positions = new();
        public MapId Map;
        public float Range;
        public GameTick Tick;
        public TimeSpan Time;
        public int Revision;
    }

    private sealed class Viewer
    {
        public HashSet<NetEntity> Visible = new();
        public TimeSpan Expires;
        public int RemovalStart;
    }

    // Pooled collections to avoid per-request heap churn
    private Dictionary<EntityUid, Report> _reports = new();
    private Dictionary<ICommonSession, Viewer> _viewers = new();
    private Dictionary<BlipConfig, ushort> _paletteIndex = new();
    private List<RemovedBlip> _removed = new();
    private List<RemovedBlip> _outgoing = new();
    private TimeSpan _nextCleanup;
    private int _revision;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<RequestBlipsEvent>(OnBlipsRequested);
        SubscribeLocalEvent<RadarBlipComponent, ComponentShutdown>(OnBlipShutdown);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _reports.Clear();
            _viewers.Clear();
            _removed.Clear();
            _nextCleanup = TimeSpan.Zero;
        });
    }

    private void OnBlipsRequested(RequestBlipsEvent ev, EntitySessionEventArgs args)
    {
        if (!TryGetEntity(ev.Radar, out var radarUid) || !TryComp<RadarConsoleComponent>(radarUid, out var radar))
            return;

        var session = args.SenderSession;
        if (!_viewers.TryGetValue(session, out var viewer))
            _viewers.Add(session, viewer = new Viewer());
        else
            SendRemovals(session, viewer);

        var report = GetReport(radarUid.Value, radar);
        viewer.RemovalStart = _removed.Count;
        viewer.Visible.Clear();
        foreach (var blip in report.Blips)
            viewer.Visible.Add(blip.Uid);
        viewer.Expires = _timing.CurTime + TimeSpan.FromSeconds(3);
        RaiseNetworkEvent(report, session);
    }

    private GiveBlipsEvent GetReport(EntityUid uid, RadarConsoleComponent radar)
    {
        var sourcesEv = new GetRadarSourcesEvent();
        RaiseLocalEvent(uid, ref sourcesEv);
        var observer = Transform(uid);
        var key = observer.GridUid ?? uid;
        if (!_reports.TryGetValue(key, out var report))
            _reports.Add(key, report = new Report());
        else if (report.Tick == _timing.CurTick && report.Revision == _revision && report.Range == radar.MaxRange &&
                 report.Map == observer.MapID && SameSources(report.Sources, sourcesEv.Sources, uid))
            return report.Data;

        report.Map = observer.MapID;
        report.Tick = _timing.CurTick;
        report.Time = _timing.CurTime;
        report.Range = radar.MaxRange;
        report.Revision = _revision;
        // Reuse pooled sources list
        report.Sources.Clear();
        report.Positions.Clear();
        if (sourcesEv.Sources != null)
            report.Sources.AddRange(sourcesEv.Sources);
        else
            report.Sources.Add(uid);
        foreach (var source in report.Sources)
            report.Positions.Add(_xform.GetWorldPosition(source));

        _paletteIndex.Clear();
        report.Data.Blips.Clear();
        report.Data.Missiles.Clear();
        report.Data.ConfigPalette.Clear();
        report.Data.HitscanLines.Clear();
        report.Data.HullHits.Clear();
        AssembleBlipsReport(report, observer);
        AssembleHitscanReport(report);
        AssembleHullHits(report, observer.GridUid);
        return report.Data;
    }

    private static bool SameSources(List<EntityUid> cached, List<EntityUid>? sources, EntityUid uid)
    {
        if (sources == null)
            return cached.Count == 1 && cached[0] == uid;
        if (cached.Count != sources.Count)
            return false;
        for (var i = 0; i < sources.Count; i++)
        {
            if (cached[i] != sources[i])
                return false;
        }
        return true;
    }

    private void OnBlipShutdown(EntityUid blipUid, RadarBlipComponent component, ComponentShutdown args)
    {
        if (_viewers.Count == 0)
            return;
        _revision++;
        _removed.Add(new RemovedBlip(GetNetEntity(blipUid), TerminatingOrDeleted(blipUid)));
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        if (now >= _nextCleanup)
        {
            _nextCleanup = now + TimeSpan.FromSeconds(1);
            foreach (var (key, report) in _reports)
            {
                if ((now - report.Time).TotalSeconds > 3)
                    _reports.Remove(key);
            }
        }
        foreach (var (session, viewer) in _viewers)
        {
            if (now > viewer.Expires || session.Status == SessionStatus.Disconnected)
                _viewers.Remove(session);
            else if (_removed.Count > 0)
            {
                SendRemovals(session, viewer);
                viewer.RemovalStart = 0;
            }
        }
        _removed.Clear();
    }

    private void SendRemovals(ICommonSession session, Viewer viewer)
    {
        _outgoing.Clear();
        for (var i = viewer.RemovalStart; i < _removed.Count; i++)
        {
            var removal = _removed[i];
            if (viewer.Visible.Remove(removal.Uid))
                _outgoing.Add(removal);
        }
        if (_outgoing.Count > 0)
            RaiseNetworkEvent(new BlipRemovalEvent(_outgoing.ToArray()), session);
    }

    private void AssembleHullHits(Report report, EntityUid? own)
    {
        var hits = report.Data.HullHits;
        var query = EntityQueryEnumerator<GridStructuralStressComponent, TransformComponent>();
        while (query.MoveNext(out var grid, out var stress, out var xform))
        {
            if (stress.HullHits.Count == 0 || xform.MapID != report.Map)
                continue;
            if (grid == own)
            {
                hits.AddRange(stress.HullHits);
                continue;
            }
            if (hits.Count >= 32 || TryComp<IFFComponent>(grid, out var iff) && (iff.Flags & IFFFlags.Hide) != 0)
                continue;
            var matrix = _xform.GetWorldMatrix(xform);
            var detected = false;
            foreach (var hit in stress.HullHits)
            {
                if (!NearAnySources(Vector2.Transform(hit.Position, matrix), report.Positions, report.Range))
                    continue;
                if (!detected && _detection.IsGridDetected(grid, report.Sources) != DetectionLevel.Detected)
                    break;
                detected = true;
                hits.Add(hit);
                if (hits.Count >= 32)
                    break;
            }
        }
    }

    private void AssembleBlipsReport(Report report, TransformComponent observer)
    {
        if (observer.MapUid is not { } map)
            return;
        var radarGrid = observer.GridUid;
        var netMap = GetNetEntity(map);
        var data = report.Data;
        var seekers = GetEntityQuery<TargetSeekingComponent>();
        var guided = GetEntityQuery<TargetGuidedComponent>();
        var blipQuery = EntityQueryEnumerator<RadarBlipComponent, TransformComponent, PhysicsComponent>();
        while (blipQuery.MoveNext(out var blipUid, out var blip, out var blipXform, out var blipPhysics))
        {
            if (!blip.Enabled || blipXform.MapID != report.Map)
                continue;

            var blipGrid = blipXform.GridUid;
            if (blip.RequireNoGrid && blipGrid != null // if we want no grid but we are on a grid
                || !blip.VisibleFromOtherGrids && blipGrid != radarGrid // or if we don't want to be visible from other grids but we're on another grid
                || !NearAnySources(_xform.GetWorldPosition(blipXform), report.Positions, blip.MaxDistance))
                continue; // don't show this blip

            var netBlipUid = GetNetEntity(blipUid);
            var configIdx = GetOrAddConfig(data.ConfigPalette, blip.Config);
            // Check for SACLOS/mouse-guided missiles to add their directional lines to the console.
            if (guided.TryGetComponent(blipUid, out var guidance) && guidance.RadarLines)
                data.Missiles.Add(new(netBlipUid, guidance.CurrentSpeed * 0.2f, 0));
            else if (seekers.TryGetComponent(blipUid, out var seeker) && seeker.ArcLines)
                data.Missiles.Add(new(netBlipUid, seeker.MaxSpeed * 0.2f, MathHelper.DegreesToRadians(seeker.ScanArc)));

            if (blipXform.ParentUid == map && blipGrid == null)
            {
                data.Blips.Add(new(netBlipUid, new NetCoordinates(netMap, blipXform.LocalPosition),
                    blipPhysics.LinearVelocity, blipXform.LocalRotation, configIdx, null));
                continue;
            }
            var blipVelocity = _physics.GetMapLinearVelocity(blipUid, blipPhysics, blipXform);

            // due to PVS being a thing, things will break if we try to parent to not the map or a grid
            var coord = blipXform.Coordinates;
            if (blipXform.ParentUid != blipXform.MapUid && blipXform.ParentUid != blipGrid)
                coord = _xform.WithEntityId(coord, blipGrid ?? blipXform.MapUid!.Value);

            var gridCfg = (BlipConfig?)null;
            var rotation = _xform.GetWorldRotation(blipXform);

            // we're parented to either the map or a grid and this is relative velocity so account for grid movement
            if (blipGrid != null)
            {
                var gridXform = Transform(blipGrid.Value);
                if (TryComp<PhysicsComponent>(blipGrid.Value, out var gridBody)) // prevent log spam
                    blipVelocity -= _physics.GetLinearVelocity(blipGrid.Value, coord.Position, gridBody);
                // it's local-frame velocity so rotate it too
                blipVelocity = (-gridXform.LocalRotation).RotateVec(blipVelocity);
                // and also offset the rotation
                rotation -= gridXform.LocalRotation;
                // and hijack our shape if we want to
                gridCfg = blip.GridConfig;
            }

            ushort? gridConfigIdx = gridCfg is { } gridCf ? GetOrAddConfig(data.ConfigPalette, gridCf) : null;

            // ideally we would handle blips being culled by detection on server but detection grid culling is already clientside so might as well
            data.Blips.Add(new(netBlipUid, GetNetCoordinates(coord), blipVelocity, rotation, configIdx, gridConfigIdx));
        }
    }

    /// <summary>
    /// Gets or create palette index for blip config.
    /// </summary>
    private ushort GetOrAddConfig(List<BlipConfig> palette, BlipConfig config)
    {
        if (palette.Count > 0 && palette[^1] == config)
            return (ushort) (palette.Count - 1);
        if (_paletteIndex.TryGetValue(config, out var index))
            return index;
        if (palette.Count >= ushort.MaxValue)
        {
            Log.Error($"Blip config count overflow! Reached max {ushort.MaxValue}, but trying to add more.");
            return 0;
        }
        index = (ushort) palette.Count;
        palette.Add(config);
        _paletteIndex[config] = index;
        return index;
    }

    /// <summary>
    /// Assembles trajectory information for hitscan projectiles to be displayed on radar
    /// </summary>
    private void AssembleHitscanReport(Report report)
    {
        var hitscanQuery = EntityQueryEnumerator<HitscanRadarComponent, TransformComponent>();
        while (hitscanQuery.MoveNext(out var hitscan, out var xform))
        {
            if (!hitscan.Enabled || xform.MapID != report.Map)
                continue;
            if (!NearAnySources(hitscan.StartPosition, report.Positions, report.Range) &&
                !NearAnySources(hitscan.EndPosition, report.Positions, report.Range))
                continue;
            report.Data.HitscanLines.Add(new(hitscan.StartPosition, hitscan.EndPosition, hitscan.LineThickness, hitscan.RadarColor));
        }
    }

    private static bool NearAnySources(Vector2 coord, List<Vector2> sources, float range)
    {
        var rsqr = range * range;
        foreach (var pos in sources)
        {
            if (Vector2.DistanceSquared(pos, coord) < rsqr)
                return true;
        }
        return false;
    }
}
