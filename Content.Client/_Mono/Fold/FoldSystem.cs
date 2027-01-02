using System.Numerics;
using Content.Client.Eye;
using Content.Client.Items.Systems;
using Content.Client.Viewport;
using Content.Shared._Mono.Fold;
using Content.Shared.Ghost;
using Content.Shared.Hands;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Client.GameObjects;
using Robust.Client.GameStates;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Fold;

public sealed partial class FoldSystem : SharedFoldSystem
{
    [Dependency] private IClientGameStateManager _states = default!;
    [Dependency] private SharedMoverController _mover = default!;
    [Dependency] private SharedEyeSystem _eyes = default!;
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private ItemSystem _items = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private const float OpenDuration = 0.22f;
    private readonly Dictionary<Face, (TimeSpan Start, TimeSpan? End)> _opened = new();
    private readonly List<(FoldTraceEvent Beam, TimeSpan Start)> _beams = new();
    private readonly Pass _main = new();
    private readonly Pass _nested = new();
    private static readonly ProtoId<ShaderPrototype> Cut = "FoldCut";
    private static readonly ProtoId<ShaderPrototype> Trail = "FoldTrail";
    private readonly List<ShaderInstance> _trails = new();

    private ShaderInstance Instance(List<ShaderInstance> pool, ProtoId<ShaderPrototype> id, int index)
    {
        while (pool.Count <= index)
            pool.Add(_prototypes.Index(id).InstanceUnique());
        return pool[index];
    }

    private sealed class PortalOverlay(FoldSystem system) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities | OverlaySpace.WorldSpace;
        protected override void Draw(in OverlayDrawArgs args) => system.DrawPortals(args);
    }

    private sealed class TraceOverlay(FoldSystem system) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;
        protected override void Draw(in OverlayDrawArgs args) => system.DrawBeams(args);
    }

    public override void Initialize()
    {
        base.Initialize();
        _states.GameStateApplied += OnStateApplied;
        SubscribeLocalEvent<BeforeViewportRenderEvent>(OnBeforeViewportRender);
        SubscribeNetworkEvent<FoldTraceEvent>(OnBeam);
        SubscribeLocalEvent<FoldProjectorComponent, ComponentStartup>((Entity<FoldProjectorComponent> gun, ref ComponentStartup _) => UpdateProjector(gun));
        SubscribeLocalEvent<FoldProjectorComponent, AfterAutoHandleStateEvent>(OnProjectorState);
        SubscribeLocalEvent<FoldProjectorComponent, GetInhandVisualsEvent>(OnHeld, after: [typeof(ItemSystem)]);
        _overlays.AddOverlay(new TraceOverlay(this));
        _overlays.AddOverlay(new LightOverlay(this) { ZIndex = Content.Client.Light.AfterLightTargetOverlay.ContentZIndex + 3 });
        _overlays.AddOverlay(new PortalOverlay(this) { ZIndex = (int) Content.Shared.DrawDepth.DrawDepth.Walls + 1 });
    }

    public override void Shutdown()
    {
        _states.GameStateApplied -= OnStateApplied;
        _overlays.RemoveOverlay<TraceOverlay>();
        _overlays.RemoveOverlay<LightOverlay>();
        foreach (var shader in _lightShaders)
            shader.Dispose();
        _overlays.RemoveOverlay<PortalOverlay>();
        _main.Dispose();
        _nested.Dispose();
        foreach (var shader in _trails)
            shader.Dispose();
        base.Shutdown();
    }

    private void OnStateApplied(GameStateAppliedArgs args)
    {
        // Remote bodies get a next-tick pose without running the predicted transfer.
        Collect();
        foreach (var face in Faces)
        {
            if (!Partner(face, out var other))
                continue;

            var entry = GetMouth(face);
            var exit = GetMouth(other);
            foreach (var uid in Nearby(entry))
            {
                var xform = Transform(uid);
                if (!xform.ActivelyLerping || xform.PredictedLerp || xform.NextPosition is not { } next ||
                    xform.LerpParent != xform.ParentUid || !xform.ParentUid.IsValid())
                    continue;

                var matrix = Xforms.GetWorldMatrix(xform.ParentUid);
                var from = Vector2.Transform(xform.PrevPosition, matrix);
                var to = Vector2.Transform(next, matrix);
                if (!AtMouth(from, entry) || !AtMouth(to, exit))
                    continue;

                var mapped = exit.Center.Position + entry.TurnTo(exit).RotateVec(from - entry.Center.Position);
                if (Vector2.DistanceSquared(mapped, to) < Vector2.DistanceSquared(from, to))
                    xform.LerpParent = EntityUid.Invalid;
            }
        }
    }

    private static bool AtMouth(Vector2 position, Mouth mouth)
    {
        var delta = position - mouth.Center.Position;
        return Vector2.Dot(delta, mouth.Normal) is >= -0.01f and <= 1.5f &&
               MathF.Abs(Vector2.Dot(delta, mouth.Tangent)) <= 0.51f;
    }

    protected override void OnTransferred(EntityUid uid)
    {
        var xform = Transform(uid);
        if (xform.ActivelyLerping)
        {
            xform.LerpParent = EntityUid.Invalid;
            Xforms.SetLocalPositionRotation(uid, xform.LocalPosition, xform.LocalRotation, xform);
        }

        if (!TryComp<InputMoverComponent>(uid, out var mover) || !TryComp<LerpingEyeComponent>(uid, out var eye))
            return;

        var rotation = -_mover.GetParentGridAngle(mover);
        eye.LastRotation = eye.TargetRotation = rotation;
        _eyes.SetRotation(uid, rotation);
    }

    private void OnProjectorState(Entity<FoldProjectorComponent> gun, ref AfterAutoHandleStateEvent args)
        => UpdateProjector(gun);

    protected override void UpdateProjector(Entity<FoldProjectorComponent> gun)
    {
        if (!TryComp<SpriteComponent>(gun, out var sprite) ||
            !_sprites.LayerMapTryGet((gun, sprite), "glow", out var layer, false) ||
            sprite[layer].Color == gun.Comp.CurrentColor)
            return;

        _sprites.LayerSetColor((gun, sprite), layer, gun.Comp.CurrentColor);
        _items.VisualsChanged(gun);
    }

    private void OnHeld(Entity<FoldProjectorComponent> gun, ref GetInhandVisualsEvent args)
    {
        if (args.Layers.Count == 0 || args.Layers[0].Item2 is not { State: { } state } layer)
            return;

        args.Layers.Add(($"{state}-glow", new PrototypeLayerData
        {
            RsiPath = layer.RsiPath,
            State = $"{state}-glow",
            Shader = "unshaded",
            Color = gun.Comp.CurrentColor,
        }));
    }

    private void OnBeam(FoldTraceEvent trace) => _beams.Add((trace, Timing.RealTime));

    protected override void Beam(EntityUid user, FoldTraceEvent trace) => OnBeam(trace);

    private static Vector3 Tint(Color color)
    {
        var linear = Color.FromSrgb(color);
        return new Vector3(linear.R, linear.G, linear.B);
    }

    private sealed class Pass : IDisposable
    {
        public IClydeViewport? Target;
        public IEye? Eye;
        public Vector2 Viewer;
        public readonly List<(Face Face, Mouth Mouth, Texture? View, Box2 Region, float Opacity)> Visible = new();
        public readonly List<ShaderInstance> Cuts = new();
        public readonly List<IClydeViewport> Exits = new();

        public void Dispose()
        {
            foreach (var exit in Exits)
                exit.Dispose();
            foreach (var shader in Cuts)
                shader.Dispose();
        }
    }

    private void OnBeforeViewportRender(ref BeforeViewportRenderEvent args)
    {
        var viewport = args.Viewport;
        _main.Target = _nested.Target = null;
        if (viewport.Eye is not { } eye || eye.Position.MapId == MapId.Nullspace)
            return;

        Collect();
        var now = Timing.RealTime;
        foreach (var face in Faces)
        {
            if (!_opened.TryGetValue(face, out var animation) || animation.End != null)
                _opened[face] = (now, null);
        }

        foreach (var (face, animation) in _opened)
        {
            if (Faces.Contains(face))
                continue;

            var end = animation.End ?? now + TimeSpan.FromSeconds(Math.Min(OpenDuration, (now - animation.Start).TotalSeconds));
            if (end <= now || HasComp<FoldSurfaceComponent>(face.Wall) ||
                !TryComp(face.Wall, out TransformComponent? wall) || !wall.Anchored || wall.GridUid == null)
                _opened.Remove(face);
            else
                _opened[face] = (animation.Start, end);
        }

        _lightFocus = eye.Position;
        PrepareView(_main, viewport, eye.Position.Position);
    }

    private void PrepareView(Pass pass, IClydeViewport viewport, Vector2 viewer,
        EntityUid? exitWall = null, Mouth exit = default)
    {
        var eye = viewport.Eye!;
        pass.Visible.Clear();
        pass.Viewer = viewer;
        var through = eye.DrawFov || !HasComp<GhostComponent>(_player.LocalEntity);
        var bounds = new Box2(Vector2.Zero, viewport.Size);
        var slot = 0;
        foreach (var (face, animation) in _opened)
        {
            if (face.Wall == exitWall)
                continue;

            var mouth = GetMouth(face);
            if (exitWall != null && !InAperture(exit, viewer, mouth.Center.Position))
                continue;
            var delta = eye.Position.Position - mouth.Center.Position;
            var side = MathF.Abs(Vector2.Dot(delta, mouth.Tangent));
            var depth = Vector2.Dot(delta, mouth.Normal);
            var grazing = Math.Clamp((side - 0.49f) / 0.08f, 0f, 1f);
            var opacity = 1f - grazing * (1f - Math.Clamp(depth / (0.45f + side * 0.15f), 0f, 1f));
            opacity *= Math.Clamp(16f - delta.Length(), 0f, 1f);
            if (opacity <= 0f || !Visible(eye.Position, _player.LocalEntity, mouth))
                continue;

            var center = viewport.WorldToLocal(mouth.Center.Position);
            var normal = viewport.WorldToLocal(mouth.Center.Position + mouth.Normal) - center;
            if (!bounds.Enlarged(normal.Length()).Contains(center))
                continue;

            var partner = default(Face);
            var linked = animation.End == null && through && Partner(face, out partner);
            var region = Crop(viewport.Size, center, normal, viewport.WorldToLocal(mouth.Center.Position + mouth.Tangent) - center,
                viewport.WorldToLocal(viewer), linked);

            Texture? view = null;
            if (linked)
                view = RenderExit(pass, slot++, viewport, mouth, partner, ref region);
            pass.Visible.Add((face, mouth, view, region, opacity));
        }

        pass.Target = viewport;
        pass.Eye = eye;
    }

    private static bool InAperture(Mouth exit, Vector2 viewer, Vector2 point)
    {
        var from = viewer - exit.Center.Position;
        var to = point - exit.Center.Position;
        var gap = MathF.Max(0.01f, -Vector2.Dot(from, exit.Normal));
        var depth = Vector2.Dot(to, exit.Normal);
        if (depth < -0.5f)
            return false;

        var side = Vector2.Dot(to * gap + from * depth, exit.Tangent);
        return MathF.Abs(side) <= 0.5f * (gap + depth) + gap;
    }

    private static Box2 Crop(Vector2 size, Vector2 center, Vector2 normal, Vector2 tangent, Vector2 viewer, bool linked)
    {
        var half = Vector2.Abs(tangent) * 0.52f;
        var min = Vector2.Min(center, center - normal) - half;
        var max = Vector2.Max(center, center - normal) + half;
        if (linked && normal.LengthSquared() > 0f)
        {
            var far = Vector2.Dot(center - size * 0.5f, normal) + Vector2.Dot(size * 0.5f, Vector2.Abs(normal));
            var gap = MathF.Max(0.01f * normal.LengthSquared(), Vector2.Dot(viewer - center, normal));
            var scale = MathF.Max(0f, far / gap);
            var end = center - normal * (MathF.Max(0f, far) / normal.LengthSquared())
                - tangent * (Vector2.Dot(viewer - center, tangent) / tangent.LengthSquared() * scale);
            min = Vector2.Min(min, end - half * (1f + scale));
            max = Vector2.Max(max, end + half * (1f + scale));
        }

        return new Box2(Vector2.Clamp(min - new Vector2(3f), Vector2.Zero, size),
            Vector2.Clamp(max + new Vector2(3f), Vector2.Zero, size));
    }

    private void DrawPortals(in OverlayDrawArgs args)
    {
        var viewport = args.Viewport;
        var pass = viewport == _main.Target ? _main : _nested;
        if (viewport != pass.Target || viewport.Eye != pass.Eye)
            return;

        var exterior = args.Space == OverlaySpace.WorldSpace;
        var handle = args.WorldHandle;
        for (var i = 0; i < pass.Visible.Count; i++)
        {
            var (face, mouth, view, region, opacity) = pass.Visible[i];
            if (exterior && view == null)
                continue;

            var center = viewport.WorldToLocal(mouth.Center.Position);
            var shader = Instance(pass.Cuts, Cut, i * 2 + (exterior ? 1 : 0));
            shader.SetParameter("region", new Vector4(region.BottomLeft, region.Width, region.Height));
            shader.SetParameter("center", center);
            shader.SetParameter("normalAxis", viewport.WorldToLocal(mouth.Center.Position + mouth.Normal) - center);
            shader.SetParameter("sideAxis", viewport.WorldToLocal(mouth.Center.Position + mouth.Tangent) - center);
            shader.SetParameter("viewer", viewport.WorldToLocal(pass.Viewer));
            var (start, end) = _opened[face];
            var age = end is { } close ? close - Timing.RealTime : Timing.RealTime - start;
            shader.SetParameter("opening", Math.Clamp((float) age.TotalSeconds / OpenDuration, 0f, 1f));
            shader.SetParameter("visibility", opacity);
            shader.SetParameter("tint", Tint(face.Color));
            shader.SetParameter("linked", view != null ? 1f : 0f);
            shader.SetParameter("exterior", exterior);
            handle.UseShader(shader);
            var origin = viewport.LocalToWorld(region.Center).Position;
            var size = region.Size / viewport.RenderScale / EyeManager.PixelsPerMeter * pass.Eye!.Zoom;
            var quad = new Box2Rotated(Box2.CenteredAround(origin, size), -pass.Eye.Rotation, origin);
            handle.DrawTextureRect(view ?? Texture.White, quad);
            handle.UseShader(null);
        }
    }

    public override void FrameUpdate(float frameTime)
    {
        while (_beams.Count > 0 && (Timing.RealTime - _beams[0].Start).TotalSeconds >= 0.24)
            _beams.RemoveAt(0);
    }

    private void DrawBeams(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        for (var i = 0; i < _beams.Count; i++)
        {
            var (beam, start) = _beams[i];
            if (beam.Start.MapId != args.MapId)
                continue;

            var line = beam.End - beam.Start.Position;
            var length = line.Length();
            var rect = new Box2(-0.5f, -0.8f, length + 0.8f, 0.8f);
            var shader = Instance(_trails, Trail, i);
            shader.SetParameter("span", length);
            shader.SetParameter("tint", Tint(beam.Color));
            shader.SetParameter("age", (float) (Timing.RealTime - start).TotalSeconds / 0.24f);
            handle.SetTransform(beam.Start.Position, line.ToAngle());
            handle.UseShader(shader);
            handle.DrawTextureRect(Texture.White, rect);
            handle.UseShader(null);
            handle.SetTransform(Matrix3x2.Identity);
        }
    }

    private Texture RenderExit(Pass pass, int slot, IClydeViewport viewport, Mouth entry, Face partner, ref Box2 region)
    {
        var required = Vector2i.ComponentMax(Vector2i.One, region.Size.Ceiled());
        var target = slot < pass.Exits.Count ? pass.Exits[slot] : null;
        if (target == null || target.Size.X < required.X || target.Size.Y < required.Y ||
            target.Size.X > required.X + 192 || target.Size.Y > required.Y + 192)
        {
            var size = Vector2i.ComponentMin((required + 127) / 128 * 128, viewport.Size);
            target?.Dispose();
            target = _clyde.CreateViewport(size, "FoldExit");
            target.ClearColor = Color.Black;
            target.Eye = new Robust.Shared.Graphics.Eye();
            if (slot == pass.Exits.Count)
                pass.Exits.Add(target);
            else
                pass.Exits[slot] = target;
        }

        var topLeft = (region.Center - target.Size * 0.5f).Floored();
        region = Box2.FromDimensions(topLeft, target.Size);
        var camera = (Robust.Shared.Graphics.Eye) target.Eye!;
        var eye = viewport.Eye!;
        var exit = GetMouth(partner);
        var turn = entry.TurnTo(exit);
        var viewer = exit.Center.Position + turn.RotateVec(pass.Viewer - entry.Center.Position);
        camera.Position = new MapCoordinates(exit.Center.Position + exit.Normal * 0.055f, exit.Center.MapId);
        var focus = viewport.LocalToWorld(region.Center).Position;
        camera.Offset = turn.RotateVec(focus - entry.Center.Position) - exit.Normal * 0.055f;
        camera.Rotation = eye.Rotation - turn;
        camera.Zoom = eye.Zoom;
        camera.DrawFov = true;
        camera.DrawLight = eye.DrawLight;
        target.RenderScale = viewport.RenderScale;

        if (pass == _main)
        {
            _nested.Target = null;
            PrepareView(_nested, target, viewer, partner.Wall, exit);
        }
        target.Render();
        return target.RenderTarget.Texture;
    }
}
