using System.Numerics;
using Content.Shared._Mono.Radar;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Radar;

public sealed partial class RadarBlipsSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;

    private const double BlipStaleSeconds = 3.0;
    private TimeSpan _lastRequestTime = TimeSpan.Zero;
    private static readonly TimeSpan RequestThrottle = TimeSpan.FromMilliseconds(500);

    private TimeSpan _lastUpdatedTime;
    private List<BlipNetData> _blips = new();
    private Dictionary<NetEntity, MissileVectorNetData> _missiles = new();
    private List<HitscanNetData> _hitscans = new();
    private List<BlipConfig> _configPalette = new();
    private List<RadarHullHit> _hullHits = new();
    private Dictionary<NetEntity, TimeSpan> _breakups = new();
    private HashSet<NetEntity> _removed = new();
    private uint? _computedFrame;

    // cached results to avoid allocating on every draw/frame
    private readonly List<BlipData> _cachedBlipData = new();

    public TimeSpan Now => _timing.CurTime;
    public IReadOnlyList<RadarHullHit> HullHits => _hullHits;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<GiveBlipsEvent>(HandleReceiveBlips);
        SubscribeNetworkEvent<BlipRemovalEvent>(RemoveBlip);
    }

    private void HandleReceiveBlips(GiveBlipsEvent ev, EntitySessionEventArgs args)
    {
        _computedFrame = null;
        _configPalette = ev.ConfigPalette;
        _blips = ev.Blips;
        _missiles.Clear();
        foreach (var missile in ev.Missiles)
            _missiles[missile.Uid] = missile;
        foreach (var (uid, time) in _breakups)
        {
            if ((Now - time).TotalSeconds > 0.5)
                _breakups.Remove(uid);
        }
        _hitscans = ev.HitscanLines;
        _hullHits = ev.HullHits;
        _lastUpdatedTime = Now;
    }

    private void RemoveBlip(BlipRemovalEvent args)
    {
        _computedFrame = null;
        _removed.Clear();
        foreach (var removal in args.Removals)
        {
            if (_missiles.Remove(removal.Uid) && removal.Destroyed)
                _breakups[removal.Uid] = Now;
            _removed.Add(removal.Uid);
        }
        _blips.RemoveAll(blip => _removed.Contains(blip.Uid));
    }

    public bool TryGetBreakup(NetEntity missile, out TimeSpan time) => _breakups.TryGetValue(missile, out time);

    public void RequestBlips(EntityUid console)
    {
        // Only request if we have a valid console
        if (!Exists(console))
            return;

        // Add request throttling to avoid network spam
        if (Now - _lastRequestTime < RequestThrottle)
            return;

        _lastRequestTime = Now;

        var netConsole = GetNetEntity(console);
        var ev = new RequestBlipsEvent(netConsole);
        RaiseNetworkEvent(ev);
    }

    /// <summary>
    /// Gets the current blips as world positions with their scale, color and shape.
    /// </summary>
    public List<BlipData> GetCurrentBlips()
    {
        if (_computedFrame == _timing.CurFrame)
            return _cachedBlipData;
        _computedFrame = _timing.CurFrame;
        // clear the cache and bail early if the data is stale
        _cachedBlipData.Clear();
        var elapsed = (float) (Now - _lastUpdatedTime).TotalSeconds;
        if (elapsed > BlipStaleSeconds)
            return _cachedBlipData;

        NetEntity? lastParent = null;
        EntityUid parentId = default;
        var parentRotation = Angle.Zero;
        var matrix = Matrix3x2.Identity;
        var mapId = MapId.Nullspace;
        PhysicsComponent? body = null;
        // populate the cached list instead of allocating a new one each frame
        foreach (var blip in _blips)
        {
            if (!float.IsFinite(blip.Position.X) || !float.IsFinite(blip.Position.Y))
                continue;
            if (lastParent != blip.Position.NetEntity)
            {
                var uid = GetEntity(blip.Position.NetEntity);
                if (!TryComp(uid, out TransformComponent? xform))
                    continue;
                lastParent = blip.Position.NetEntity;
                parentId = uid;
                mapId = xform.MapID;
                (_, parentRotation, matrix) = _xform.GetWorldPositionRotationMatrix(xform);
                TryComp(uid, out body);
            }

            var predictedPos = blip.Position.Position + blip.Vel * elapsed;
            var predictedMap = new MapCoordinates(Vector2.Transform(predictedPos, matrix), mapId);
            var config = _configPalette[blip.ConfigIndex];
            var rotation = blip.Rotation + parentRotation;
            // hijack our shape if we're on a grid and we want to do that
            EntityUid? grid = null;
            if (_map.TryFindGridAt(predictedMap, out var found, out _))
            {
                grid = found;
                if (blip.OnGridConfigIndex is { } gridIdx)
                    config = _configPalette[gridIdx];
            }

            MissileVectorNetData? missile = null;
            var velocity = Vector2.Zero;
            if (_missiles.TryGetValue(blip.Uid, out var vector))
            {
                missile = vector;
                velocity = parentRotation.RotateVec(blip.Vel);
                if (body != null)
                    velocity += _physics.GetLinearVelocity(parentId, predictedPos, body);
            }
            _cachedBlipData.Add(new(blip.Uid, predictedMap, rotation, grid, config, missile, velocity));
        }

        return _cachedBlipData;
    }

    /// <summary>
    /// Gets the hitscan lines to be rendered on the radar
    /// </summary>
    public List<HitscanNetData> GetHitscanLines()
    {
        if ((Now - _lastUpdatedTime).TotalSeconds > BlipStaleSeconds)
            return new();

        return _hitscans;
    }
}

public record struct BlipData
(
    NetEntity NetUid,
    MapCoordinates Position,
    Angle Rotation,
    EntityUid? GridUid,
    BlipConfig Config,
    MissileVectorNetData? Missile,
    Vector2 Velocity
);
