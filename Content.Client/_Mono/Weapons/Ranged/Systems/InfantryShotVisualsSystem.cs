using System.Numerics;
using Content.Shared._Emberfall.Weapons.Ranged;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared.GameTicking;
using Content.Shared.Projectiles;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Weapons.Ranged.Systems;

public sealed partial class InfantryShotVisualsSystem : EntitySystem
{
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private OccluderSystem _occluders = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const int TrackLimit = 64;
    private const int LightLimit = 8;
    private const int MuzzleLimit = 32;
    private List<Muzzle> _muzzles = new(MuzzleLimit);
    private const int SmokeLimit = 384;
    private Dictionary<EntityUid, Shot> _shots = new(TrackLimit);
    private List<EntityUid> _expired = new(TrackLimit);
    private List<Flash> _flashes = new(LightLimit);
    private EntityUid[] _lightPool = new EntityUid[LightLimit];
    private InfantryShotOverlay.Smoke[] _smoke = new InfantryShotOverlay.Smoke[SmokeLimit];
    private int _smokeNext;
    private int _smokeCount;
    private MapId _map;
    private double _clock;
    private InfantryShotOverlay _overlay = default!;

    public override void Initialize()
    {
        _overlay = new InfantryShotOverlay(this, _eye, _overlays, _prototypes);
        _overlays.AddOverlay(_overlay);
        SubscribeNetworkEvent<RoundRestartCleanupEvent>(OnRoundRestart);
    }

    public override void Shutdown()
    {
        Clear();
        _overlays.RemoveOverlay(_overlay);
        _overlay.Dispose();
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args) => Clear();

    private void Clear()
    {
        _shots.Clear();
        _flights.Clear();
        _muzzles.Clear();
        _smokeNext = 0;
        _smokeCount = 0;
        _flashes.Clear();
        for (var i = 0; i < _lightPool.Length; i++)
        {
            var uid = _lightPool[i];
            _lightPool[i] = EntityUid.Invalid;
            if (!uid.IsValid() || TerminatingOrDeleted(uid))
                continue;

            if (_lights.TryGetLight(uid, out var light))
                _lights.SetEnabled(uid, false, light);
            QueueDel(uid);
        }
    }

    public override void FrameUpdate(float frameTime)
    {
        _clock += frameTime;
        while (_muzzles.Count > 0 && _muzzles[0].End <= _clock)
            _muzzles.RemoveAt(0);
        while (_smokeCount != 0)
        {
            var oldest = (_smokeNext - _smokeCount + SmokeLimit) % SmokeLimit;
            if (_smoke[oldest].End > _clock)
                break;
            _smokeCount--;
        }

        var eye = _eye.CurrentEye;
        var origin = eye.Position;
        if (_map != origin.MapId)
        {
            Clear();
            _map = origin.MapId;
        }
        if (_map == MapId.Nullspace || _eye.MainViewport is not Control viewport)
        {
            if (_shots.Count != 0 || _flashes.Count != 0 || _flights.Count != 0)
                Clear();
            return;
        }

        _expired.Clear();
        foreach (var (uid, shot) in _shots)
        {
            if (shot.SeenAt < _clock - 0.25 || TerminatingOrDeleted(uid))
                _expired.Add(uid);
        }
        foreach (var uid in _expired)
            _shots.Remove(uid);

        _flashes.Clear();
        var lastFrame = _clock - frameTime;
        var maxStep = Math.Clamp(frameTime * 90f, 0.35f, 1.8f);
        UIBox2 bounds = viewport.GlobalPixelRect;
        var worldToScreen = _eye.MainViewport.GetWorldToScreenMatrix();
        foreach (var muzzle in _muzzles)
        {
            var life = muzzle.FlashLife(_clock);
            if (life <= 0f || muzzle.Profile.MuzzleLight <= 0f || muzzle.Origin.MapId != _map)
                continue;

            var point = muzzle.Origin.Position + muzzle.Direction * (muzzle.Profile.MuzzleLength * muzzle.Scale * 0.3f);
            var lightPosition = new MapCoordinates(point, _map);
            if (!bounds.Contains(Vector2.Transform(point, worldToScreen)) || (eye.DrawFov && !_occluders.InRangeUnoccluded(origin, lightPosition, 0f, false)))
                continue;

            var brightness = life * muzzle.Strength;
            AddFlash(new Flash(lightPosition, muzzle.Profile, brightness * brightness * muzzle.Profile.MuzzleLight,
                Vector2.DistanceSquared(point, origin.Position)));
        }

        var metadata = GetEntityQuery<MetaDataComponent>();
        var tracers = GetEntityQuery<TracerComponent>();
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<InfantryShotVisualsComponent, ProjectileComponent, TransformComponent, SpriteComponent>();
        var checkedCount = 0;
        while (checkedCount < TrackLimit && query.MoveNext(out var uid, out var visuals, out var projectile, out var xform, out var sprite))
        {
            if (projectile.ProjectileSpent || xform.MapID != _map || !sprite.Visible)
                continue;

            var meta = metadata.GetComponent(uid);
            if ((meta.Flags & MetaDataFlags.Detached) != 0)
                continue;

            var point = _transform.GetWorldPosition(xform);
            if (!bounds.Contains(Vector2.Transform(point, worldToScreen)))
                continue;

            checkedCount++;
            var coordinates = new MapCoordinates(point, _map);
            if (eye.DrawFov && !_occluders.InRangeUnoccluded(origin, coordinates, 0f, false))
                continue;

            if (!_shots.TryGetValue(uid, out var shot))
            {
                if (_shots.Count >= TrackLimit || !TryProfile(visuals.StyleAndSuppression, out var profile))
                    continue;

                tracers.TryComp(uid, out var tracer);
                shot = new Shot
                {
                    Profile = profile,
                    FirstSeen = _clock,
                    SeenAt = double.NegativeInfinity,
                    Suppressed = (visuals.StyleAndSuppression & InfantryShotVisualProfilePrototype.Suppressed) != 0,
                    SecondaryPellet = (visuals.StyleAndSuppression & InfantryShotVisualProfilePrototype.SecondaryPellet) != 0,
                    TraceColor = tracer?.Color ?? Color.Transparent,
                    TraceLength = tracer == null ? 0f : TraceLength(tracer, profile),
                    TraceEnd = tracer?.Data.EndTime ?? TimeSpan.Zero,
                };
                if (!shot.SecondaryPellet && _flights.Count != 0)
                    RetireFlight(projectile, meta.LastStateApplied);
            }

            var step = Vector2.Distance(shot.Position, point);
            var continuous = shot.SeenAt >= lastFrame - 0.00001 && shot.Parent == xform.ParentUid && step <= maxStep;
            if (!continuous)
            {
                shot.TraceStart = point;
                shot.Phase = 0;
            }
            else if (step >= 0.025f &&
                     _occluders.InRangeUnoccluded(new MapCoordinates(shot.Position, _map), coordinates, maxStep, false))
            {
                var previousStart = shot.TraceStart;
                shot.TraceStart = point;
                if (shot.TraceLength > 0f && now < shot.TraceEnd)
                {
                    shot.TraceStart = Vector2.Lerp(point, shot.Position, MathF.Min(shot.TraceLength / step, 1f));
                    var back = shot.Position - previousStart;
                    var backLength = back.Length();
                    if (backLength > 0.025f && step < shot.TraceLength && _clock - shot.TraceSeenAt < 0.055 &&
                        Vector2.Dot(back, point - shot.Position) > backLength * step * 0.96f)
                    {
                        var span = Vector2.Distance(point, previousStart);
                        var start = Vector2.Lerp(point, previousStart, MathF.Min(shot.TraceLength / span, 1f));
                        if (_occluders.InRangeUnoccluded(new MapCoordinates(start, _map), coordinates, shot.TraceLength, false))
                            shot.TraceStart = start;
                    }
                    shot.TraceSeenAt = _clock;
                }

                if (!shot.Suppressed && !shot.SecondaryPellet && shot.Profile.SmokeDuration > 0)
                {
                    _smoke[_smokeNext] = new InfantryShotOverlay.Smoke(shot.Position, point, shot.Phase,
                        _clock + shot.Profile.SmokeDuration, shot.Profile);
                    _smokeNext = (_smokeNext + 1) % SmokeLimit;
                    _smokeCount = Math.Min(_smokeCount + 1, SmokeLimit);
                    shot.Phase += step;
                }
            }
            else if (step >= 0.025f)
            {
                shot.TraceStart = point;
                shot.Phase = 0;
            }

            shot.SeenAt = _clock;
            shot.Parent = xform.ParentUid;
            shot.Position = point;
            _shots[uid] = shot;

            var time = (float) (_clock - shot.FirstSeen);
            if (!shot.SecondaryPellet && time < shot.Profile.LightDuration)
            {
                var fade = 1f - time / shot.Profile.LightDuration;
                AddFlash(new Flash(coordinates, shot.Profile, fade * fade, Vector2.DistanceSquared(point, origin.Position)));
            }
        }

        UpdateFlights(origin, eye.DrawFov);
        UpdateLights();
    }

    private static float TraceLength(TracerComponent tracer, InfantryShotVisualProfilePrototype profile) =>
        MathF.Min(tracer.Length, tracer.Color == Color.White ? profile.TracerLength : 1.8f);

    internal void AddMuzzleFlash(MapCoordinates origin, Angle angle, byte style)
    {
        if (!TryProfile(style, out var profile) || profile.MuzzleDuration <= 0f)
            return;

        var suppressed = (style & InfantryShotVisualProfilePrototype.Suppressed) != 0;
        var scale = suppressed ? profile.SuppressedMuzzleScale : 1f;
        var strength = suppressed ? profile.SuppressedMuzzleStrength : 1f;
        if (scale <= 0f || strength <= 0f)
            return;

        var eye = _eye.CurrentEye;
        if (origin.MapId != eye.Position.MapId ||
            (eye.DrawFov && !_occluders.InRangeUnoccluded(eye.Position, origin, 0f, false)))
            return;

        if (_muzzles.Count >= MuzzleLimit)
            _muzzles.RemoveAt(0);
        _muzzles.Add(new Muzzle(origin, angle.ToVec(), _clock, scale, strength, profile));
    }

    private bool TryProfile(byte styleAndSuppression, out InfantryShotVisualProfilePrototype profile)
    {
        var style = (InfantryShotStyle) (styleAndSuppression & InfantryShotVisualProfilePrototype.StyleMask);
        var id = style switch
        {
            InfantryShotStyle.Standard => new ProtoId<InfantryShotVisualProfilePrototype>("Standard"),
            InfantryShotStyle.Heavy => new ProtoId<InfantryShotVisualProfilePrototype>("Heavy"),
            _ => default,
        };
        profile = default!;
        return id.Id != null && _prototypes.TryIndex(id, out profile!);
    }

    private void AddFlash(Flash flash)
    {
        var index = _flashes.Count;
        while (index > 0 && _flashes[index - 1].Distance > flash.Distance)
            index--;
        if (index == LightLimit)
            return;
        if (_flashes.Count == LightLimit)
            _flashes.RemoveAt(LightLimit - 1);
        _flashes.Insert(index, flash);
    }

    private void UpdateLights()
    {
        for (var i = 0; i < LightLimit; i++)
        {
            var uid = _lightPool[i];
            if (i >= _flashes.Count)
            {
                if (uid.IsValid() && !TerminatingOrDeleted(uid) && _lights.TryGetLight(uid, out var inactive))
                    _lights.SetEnabled(uid, false, inactive);
                continue;
            }

            var flash = _flashes[i];
            if (!uid.IsValid() || TerminatingOrDeleted(uid))
                _lightPool[i] = uid = Spawn(null, flash.Position);
            else
                _transform.SetCoordinates(uid, _transform.ToCoordinates(flash.Position));

            var light = _lights.EnsureLight(uid);
            _lights.SetRadius(uid, flash.Profile.LightRadius, light);
            _lights.SetColor(uid, flash.Profile.LightColor, light);
            _lights.SetEnergy(uid, flash.Profile.LightEnergy * flash.Fade, light);
            _lights.SetEnabled(uid, true, light);
        }
    }

    internal void Draw(InfantryShotOverlay overlay, in OverlayDrawArgs args, bool nvg)
    {
        if (args.MapId != _map)
            return;

        for (var i = 0; i < _smokeCount; i++)
        {
            ref var smoke = ref _smoke[(_smokeNext - _smokeCount + i + SmokeLimit) % SmokeLimit];
            if (smoke.End > _clock && args.WorldAABB.Intersects(Box2.FromTwoPoints(smoke.Start, smoke.Finish).Enlarged(smoke.Profile.SmokeWidth)))
                overlay.AddSmoke(smoke, (float) (smoke.End - _clock) / smoke.Profile.SmokeDuration);
        }

        foreach (var muzzle in _muzzles)
        {
            if (muzzle.End <= _clock || muzzle.Origin.MapId != args.MapId ||
                !args.WorldAABB.Enlarged(muzzle.Profile.MuzzleLength).Contains(muzzle.Origin.Position))
                continue;

            var smokeLife = muzzle.SmokeLife(_clock);
            if (smokeLife > 0f)
                overlay.AddMuzzleSmoke(muzzle.Origin.Position, muzzle.Direction, muzzle.Profile,
                    smokeLife, muzzle.Scale, muzzle.Strength, (float) (muzzle.Start % 10));

            var flashLife = muzzle.FlashLife(_clock);
            if (flashLife > 0f)
                overlay.AddMuzzle(muzzle.Origin.Position, muzzle.Direction, muzzle.Profile,
                    flashLife, muzzle.Scale, muzzle.Strength);
        }

        foreach (var flight in _flights)
        {
            if (flight.Head != flight.Tail && args.WorldAABB.Contains(flight.Head))
                overlay.AddTracer(flight.Tail, flight.Head, flight.Width, flight.Color);
        }

        foreach (var shot in _shots.Values)
        {
            var time = (float) (_clock - shot.SeenAt);
            if (!args.WorldAABB.Contains(shot.Position))
                continue;
            if (time == 0f && shot.TraceStart != shot.Position && _clock - shot.TraceSeenAt < 0.035)
            {
                var intensity = shot.SecondaryPellet ? 0.45f : 1f;
                overlay.AddTracer(shot.TraceStart, shot.Position, shot.Profile.TracerWidth,
                    shot.TraceColor.WithAlpha(shot.TraceColor.A * intensity));
            }
            if (shot.SecondaryPellet || time >= shot.Profile.HeatDuration)
                continue;
            var strength = shot.Profile.HeatStrength + (nvg ? shot.Profile.NightVisionBoost : 0f);
            overlay.AddHeat(shot.Position, shot.Profile.HeatWidth, strength * (1f - time / shot.Profile.HeatDuration));
        }
    }

    private struct Shot
    {
        public InfantryShotVisualProfilePrototype Profile;
        public EntityUid Parent;
        public Vector2 Position;
        public double FirstSeen;
        public double SeenAt;
        public float Phase;
        public bool Suppressed;
        public bool SecondaryPellet;
        public Color TraceColor;
        public float TraceLength;
        public TimeSpan TraceEnd;
        public Vector2 TraceStart;
        public double TraceSeenAt;
    }

    private record struct Muzzle(MapCoordinates Origin, Vector2 Direction, double Start, float Scale, float Strength,
        InfantryShotVisualProfilePrototype Profile)
    {
        public double End => Start + MathF.Max(Profile.MuzzleDuration, Profile.MuzzleSmokeDuration);
        public float FlashLife(double now) => 1f - (float) (now - Start) / Profile.MuzzleDuration;
        public float SmokeLife(double now) => Profile.MuzzleSmokeDuration > 0f ? 1f - (float) (now - Start) / Profile.MuzzleSmokeDuration : 0f;
    }
    private record struct Flash(MapCoordinates Position, InfantryShotVisualProfilePrototype Profile, float Fade, float Distance);
}
