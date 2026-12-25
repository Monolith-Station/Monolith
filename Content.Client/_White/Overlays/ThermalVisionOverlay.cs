// Mono Start
using System.Numerics;
using Content.Client._Mono.Overlays;
using Content.Client.Graphics;
using Content.Client.Overlays;
using Content.Client.Stealth;
using Content.Shared._White.Overlays;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Stealth.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client._White.Overlays;

public sealed partial class ThermalVisionOverlay : Overlay
{
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEntityManager _entity = default!;
    [Dependency] private ILightManager _lighting = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private const float PulseFadeInSeconds = 0.08f;
    private static ProtoId<ShaderPrototype> Shader = "ThermalVision";

    private SpriteSystem _sprites;
    private TransformSystem _transform;
    private StealthSystem _stealth;
    private ContainerSystem _container;
    private ShaderInstance _shader;
    private OverlayResourceCache<HeatTarget> _targets = new();
    private List<HeatSignature> _signatures = new();

    private bool _drawScene;
    private NightVisionOverlay? _nightVision;
    private Action _drawHeat;
    private IRenderHandle? _heatHandle;
    private Vector2 _heatScale;

    private bool _drawScope;
    public override bool RequestScreenTexture => _drawScene || _drawScope;
    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV | OverlaySpace.WorldSpace | OverlaySpace.ScreenSpace;

    public ThermalVisionComponent? Comp;

    public ThermalVisionOverlay()
    {
        IoCManager.InjectDependencies(this);

        _occluders = _entity.System<OccluderSystem>();
        _sprites = _entity.System<SpriteSystem>();
        _container = _entity.System<ContainerSystem>();
        _transform = _entity.System<TransformSystem>();
        _stealth = _entity.System<StealthSystem>();
        _shader = _prototypes.Index(Shader).InstanceUnique();
        _drawHeat = DrawHeat;

        ZIndex = -1;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye is not { } eye || _player.LocalEntity == null)
            return false;

        _drawScope = false;
        _drawScene = false;
        if (args.Space == OverlaySpace.WorldSpaceBelowFOV)
        {
            PrepareScope(args);
            return false;
        }

        if (args.Space == OverlaySpace.ScreenSpace)
            return Scope is { Readout: true } && ScopeBounds(args.Viewport) != Vector4.Zero;

        _drawScope = ScopeBounds(args.Viewport) != Vector4.Zero;
        if (Comp is not { } comp)
            return _drawScope;

        _overlays.TryGetOverlay(out _nightVision);
        _drawScene = comp.DrawOverlay && _nightVision == null && _lighting.DrawLighting && eye.DrawLight;
        return true;
    }

    internal bool TryGetGoggleMask(out VisionAperture aperture, out float opacity)
    {
        aperture = default;
        opacity = 0f;
        if (Comp is not { IsEquipment: true, DrawOverlay: true, ViewCircleRadius: > 0f } comp || _player.LocalEntity == null)
            return false;

        aperture = new VisionAperture(comp.ViewCircleRadius, 0f, 1);
        opacity = GetPulseOpacity(comp);
        return opacity > 0f;
    }

    private static float GetPulseOpacity(ThermalVisionComponent comp)
    {
        if (comp.PulseTime <= 0f)
            return 1f;

        var elapsed = comp.PulseAccumulator;
        var fadeIn = MathF.Min(PulseFadeInSeconds, comp.PulseTime * 0.1f);
        return Math.Clamp(elapsed / fadeIn, 0f, 1f) * (1f - Math.Clamp(elapsed / comp.PulseTime, 0f, 1f));
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (args.Space == OverlaySpace.ScreenSpace)
        {
            DrawReadout(args);
            return;
        }

        var cache = _targets.GetForViewport(args.Viewport, static _ => new HeatTarget());
        if (_drawScope)
            DrawScope(args, cache);

        if (Comp is not { } comp || args.Viewport.Eye is not { } eye || _drawScene && ScreenTexture == null)
            return;

        var alpha = GetPulseOpacity(comp);
        if (alpha <= 0f)
            return;

        var lensRadius = comp.IsEquipment ? comp.ViewCircleRadius : 0f;
        var maskScene = comp.DrawOverlay && lensRadius > 0f && _nightVision?.Aperture == null;
        var scope = Scope != null && cache.ScopeFrame == _timing.CurFrame ? cache.ScopeBounds : Vector4.Zero;
        var size = args.Viewport.RenderTarget.Size;
        var heat = scope != Vector4.Zero && cache.Target?.Size == size
            ? cache.Target
            : RenderHeat(args, cache, eye, size, Vector2.Zero);

        if (_drawScene)
            _shader.SetParameter("SCREEN_TEXTURE", ScreenTexture!);

        _shader.SetParameter("HEAT_TEXTURE", heat.Texture);
        _shader.SetParameter("SCOPE", scope);
        _shader.SetParameter("WHITE_HOT", !comp.BlackHot);
        _shader.SetParameter("HEAT_COLOR", comp.Color);
        _shader.SetParameter("PULSE", alpha);
        _shader.SetParameter("DRAW_SCENE", _drawScene);
        _shader.SetParameter("MASK_SCENE", maskScene);
        _shader.SetParameter("LENS_RADIUS", lensRadius);
        _shader.SetParameter("SENSOR_RESOLUTION", comp.SensorResolution);

        var handle = args.WorldHandle;
        handle.UseShader(_shader);
        handle.DrawRect(args.WorldBounds, Color.White);
        handle.UseShader(null);
    }

    private IRenderTexture RenderHeat(in OverlayDrawArgs args, HeatTarget cache, IEye eye, Vector2i size, Vector2 origin, Box2? lens = null)
    {
        if (cache.Target?.Size != size)
        {
            cache.Target?.Dispose();
            cache.Target = _clyde.CreateRenderTarget(size,
                new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb),
                name: "thermal-heat");
        }

        var matrix = args.Viewport.GetWorldToLocalMatrix();
        matrix.Translation -= origin;
        CollectHeat(args.MapId, new Box2(Vector2.Zero, size), matrix, eye.Rotation, lens);
        _heatScale = args.Viewport.RenderScale / eye.Zoom;
        PaintHeat(args, cache.Target, Color.Transparent);
        return cache.Target;
    }

    private void PaintHeat(in OverlayDrawArgs args, IRenderTexture target, Color? clear)
    {
        _heatHandle = args.RenderHandle;
        try
        {
            args.RenderHandle.RenderInRenderTarget(target, _drawHeat, clear);
        }
        finally
        {
            _heatHandle = null;
            _signatures.Clear();
        }
    }

    private void CollectHeat(MapId map, Box2 bounds, Matrix3x2 worldToViewport, Angle eyeRotation, Box2? lens)
    {
        _signatures.Clear();
        _gogglesOnly.Clear();
        var user = lens != null && _player.LocalEntity is { } viewer ? _transform.GetMapCoordinates(viewer) : MapCoordinates.Nullspace;
        var sensorBounds = Scope is { SensorResolution: > 0 } sight
            ? lens?.Enlarged(MathF.Ceiling(bounds.Height / sight.SensorResolution * 0.5f))
            : lens;
        var entities = _entity.EntityQueryEnumerator<BodyComponent, SpriteComponent, TransformComponent>();
        while (entities.MoveNext(out var uid, out var body, out var sprite, out var xform))
        {
            if (xform.MapID != map || !sprite.Visible || !body.ThermalVisibility)
                continue;

            var position = _transform.GetWorldPosition(xform);
            var spriteBounds = worldToViewport.TransformBox(_sprites.GetLocalBounds((uid, sprite)).Translated(position));
            if (!spriteBounds.Intersects(bounds))
                continue;

            if (_entity.HasComponent<SmokeAffectedComponent>(uid) || _container.TryGetOuterContainer(uid, xform, out _))
                continue;

            if (_entity.TryGetComponent(uid, out StealthComponent? stealth) && _stealth.GetVisibility(uid, stealth) <= 0.5f)
                continue;

            var signatures = _signatures;
            if (lens is { } window && sensorBounds is { } area && area.Intersects(spriteBounds) && Scope is { } scope &&
                !VisibleToSight(scope, user, map, position))
            {
                if (Comp == null || window.Contains(spriteBounds))
                    continue;

                signatures = _gogglesOnly;
            }

            var rotation = _transform.GetWorldRotation(xform) + eyeRotation;
            signatures.Add(new HeatSignature(uid, sprite, Vector2.Transform(position, worldToViewport), rotation));
        }
    }

    private void DrawHeat()
    {
        _heatHandle!.DrawingHandleScreen.SetTransform(Matrix3x2.Identity);
        foreach (var signature in _signatures)
        {
            _heatHandle.DrawEntity(signature.Uid, signature.Position, _heatScale, signature.Rotation,
                overrideDirection: signature.Sprite.EnableDirectionOverride ? signature.Sprite.DirectionOverride : null,
                sprite: signature.Sprite);
        }
    }

    protected override void DisposeBehavior()
    {
        _scopeShader?.Dispose();
        _targets.Dispose();
        _shader.Dispose();
        base.DisposeBehavior();
    }

    private sealed class HeatTarget : IDisposable
    {
        public IRenderTexture? Target;
        public Vector2i LensSize;
        public uint ScopeFrame;
        public Vector4 ScopeBounds;

        public void Dispose()
        {
            Target?.Dispose();
        }
    }

    private record struct HeatSignature(EntityUid Uid, SpriteComponent Sprite, Vector2 Position, Angle Rotation);
}
// Mono End
