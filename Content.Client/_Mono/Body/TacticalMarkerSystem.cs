using System.Numerics;
using Content.Shared._Mono.Body;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Item.ItemToggle;
using Content.Shared.ProximityDetection.Systems;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Timing;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Body;

public sealed partial class TacticalMarkerSystem : EntitySystem
{
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private ProximityDetectionSystem _proximity = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private sealed class Marker(TacticalMarkerEvent ev, TimeSpan expiry)
    {
        public TacticalMarkerEvent Data = ev;
        public TimeSpan Expires = expiry;
        public int Distance = -1;
        public string Label = string.Empty;
        public float Width;
    }

    private List<Marker> _markers = new();
    private Queue<(EntityCoordinates Point, TimeSpan Expires)> _trail = new();
    private EntityUid? _detector;
    private TimeSpan _sample;
    private EntityUid? _viewer;

    public override void Initialize()
    {
        SubscribeNetworkEvent<TacticalMarkerEvent>(OnMarker);
        _overlays.AddOverlay(new MarkerOverlay(this, _resources));
    }

    public override void Shutdown() => _overlays.RemoveOverlay<MarkerOverlay>();

    private void OnMarker(TacticalMarkerEvent ev)
    {
        if (_player.LocalEntity is not { } viewer)
            return;
        if (_viewer != viewer)
            ResetViewer(viewer);
        for (var i = _markers.Count - 1; i >= 0; i--)
        {
            if (_markers[i].Data.Sender == ev.Sender)
                _markers.RemoveAt(i);
        }
        _markers.Add(new Marker(ev, _clock.CurTime + ev.Lifetime));
    }

    private void ResetViewer(EntityUid? viewer)
    {
        _viewer = viewer;
        _markers.Clear();
        _trail.Clear();
        _detector = null;
    }

    public override void Update(float frameTime)
    {
        if (_viewer != _player.LocalEntity)
            ResetViewer(_player.LocalEntity);
        if (_viewer is not { } user)
            return;
        var now = _clock.CurTime;
        for (var i = _markers.Count - 1; i >= 0; i--)
        {
            if (now >= _markers[i].Expires)
                _markers.RemoveAt(i);
        }
        while (_trail.TryPeek(out var oldest) && oldest.Expires <= now)
            _trail.Dequeue();
        if (_sample > now)
            return;
        _sample = now + TimeSpan.FromSeconds(0.25);
        var held = _hands.GetActiveItem(user);
        if (_detector != held)
        {
            _detector = held;
            _trail.Clear();
        }
        if (held is not { } detector || !TryComp<MotionTrailComponent>(detector, out var trail) || !_toggle.IsActivated(detector))
        {
            _trail.Clear();
            return;
        }
        if (_proximity.GetTarget(detector) is not { } target || !Exists(target))
            return;
        var pos = _transform.GetMapCoordinates(target);
        var step = trail.Resolution;
        var rounded = new Vector2(MathF.Round(pos.X / step), MathF.Round(pos.Y / step)) * step;
        _trail.Enqueue((_transform.ToCoordinates(new MapCoordinates(rounded, pos.MapId)), now + trail.Lifetime));
    }

    private sealed class MarkerOverlay(TacticalMarkerSystem system, IResourceCache resources) : Overlay
    {
        private Font _font = new VectorFont(resources.GetResource<FontResource>("/Fonts/_Mono/ChakraPetch/ChakraPetch-SemiBold.ttf"), 11);
        public override OverlaySpace Space => OverlaySpace.ScreenSpace;
        private static ProtoId<ShaderPrototype> ReticleId = "MieyoReticle";
        private ShaderInstance? _reticle;

        protected override void Draw(in OverlayDrawArgs args)
        {
            if (args.ViewportControl is not { } viewport || system._viewer is not { } user ||
                system._markers.Count == 0 && system._trail.Count == 0 || !system.Exists(user))
                return;
            var transform = system._transform;
            var here = transform.GetMapCoordinates(user);
            if (here.MapId != args.MapId)
                return;
            var handle = args.ScreenHandle;
            var lower = (Vector2) args.ViewportBounds.TopLeft + new Vector2(12);
            var upper = (Vector2) args.ViewportBounds.BottomRight - new Vector2(14, 22);
            if (lower.X >= upper.X || lower.Y >= upper.Y)
                return;
            foreach (var marker in system._markers)
            {
                var ev = marker.Data;
                var point = ev.Point;
                if (ev.Anchor is { } anchor)
                {
                    var coords = system.GetCoordinates(anchor);
                    if (transform.IsValid(coords))
                        point = transform.ToMapCoordinates(coords);
                }
                if (point.MapId != args.MapId)
                    continue;
                var distance = (int) MathF.Round(Vector2.Distance(point.Position, here.Position));
                if (marker.Distance != distance)
                {
                    marker.Distance = distance;
                    marker.Label = system.Loc.GetString(ev.Mark switch
                    {
                        TacticalMark.Contact => "mmc-contact-label",
                        TacticalMark.Danger => "mmc-danger-label",
                        TacticalMark.Rally => "mmc-rally-label",
                        TacticalMark.Medical => "mmc-medical-label",
                        _ => "mmc-ping-label",
                    }, ("distance", distance)).ToUpperInvariant();
                    marker.Width = handle.GetDimensions(_font, marker.Label, 1f).X;
                }
                var screen = Vector2.Clamp(viewport.WorldToScreen(point.Position), lower, upper);
                var color = ev.Mark switch
                {
                    TacticalMark.Danger => Color.Red,
                    TacticalMark.Contact => Color.Orange,
                    TacticalMark.Rally => Color.LimeGreen,
                    TacticalMark.Medical => Color.HotPink,
                    _ => Color.Cyan,
                };
                var remaining = (float) (marker.Expires - system._clock.CurTime).TotalSeconds;
                var age = (float) ev.Lifetime.TotalSeconds - remaining;
                color = color.WithAlpha(Math.Clamp(remaining, 0f, 1f));
                _reticle ??= system._prototypes.Index(ReticleId).Instance();
                var radius = new Vector2(18 + 24 * MathF.Pow(Math.Clamp(1 - age * 2, 0, 1), 2));
                handle.UseShader(_reticle);
                handle.DrawRect(new UIBox2(screen - radius, screen + radius), color);
                handle.UseShader(null);
                var offset = screen.X + marker.Width + 17 > upper.X ? -marker.Width - 17 : 17;
                var textPos = screen + new Vector2(offset, -9);
                handle.DrawString(_font, textPos + Vector2.One, marker.Label, Color.Black.WithAlpha(color.A));
                handle.DrawString(_font, textPos, marker.Label, color);
            }
            var index = 0;
            foreach (var (coord, _) in system._trail)
            {
                index++;
                if (!transform.IsValid(coord))
                    continue;
                var point = transform.ToMapCoordinates(coord);
                if (point.MapId == args.MapId && args.WorldAABB.Contains(point.Position))
                    handle.DrawCircle(viewport.WorldToScreen(point.Position), 4, Color.Orange.WithAlpha((float) index / system._trail.Count));
            }
        }
    }
}
