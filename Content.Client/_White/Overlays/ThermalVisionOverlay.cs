// Mono Start
using System.Numerics;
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
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._White.Overlays;

public sealed partial class ThermalVisionOverlay : Overlay
{
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEntityManager _entity = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const float PulseFadeInSeconds = 0.08f;
    private static ProtoId<ShaderPrototype> Shader = "ThermalVision";

    private SpriteSystem _sprites;
    private TransformSystem _transform;
    private StealthSystem _stealth;
    private ContainerSystem _container;
    private SharedPointLightSystem _light;
    private ShaderInstance _shader;
    private OverlayResourceCache<HeatTarget> _targets = new();
    private List<HeatSignature> _signatures = new();

    private EntityUid? _lightEntity;
    private bool _drawScene;
    private NightVisionOverlay? _nightVision;
    private Action _drawHeat;
    private IRenderHandle? _heatHandle;
    private Vector2 _heatScale;

    public override bool RequestScreenTexture => _drawScene;
    public override OverlaySpace Space => OverlaySpace.WorldSpace;

    public float LightRadius;
    public ThermalVisionComponent? Comp;

    public ThermalVisionOverlay()
    {
        IoCManager.InjectDependencies(this);

        _sprites = _entity.System<SpriteSystem>();
        _container = _entity.System<ContainerSystem>();
        _transform = _entity.System<TransformSystem>();
        _stealth = _entity.System<StealthSystem>();
        _light = _entity.System<SharedPointLightSystem>();
        _shader = _prototypes.Index(Shader).InstanceUnique();
        _drawHeat = DrawHeat;

        ZIndex = -1;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (Comp is not { } comp || args.Viewport.Eye == null)
            return false;

        _overlays.TryGetOverlay(out _nightVision);
        _drawScene = comp.DrawOverlay;
        return true;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (Comp is not { } comp || args.Viewport.Eye is not { } eye || _drawScene && ScreenTexture == null)
            return;

        var player = _player.LocalEntity;
        if (!_entity.TryGetComponent(player, out TransformComponent? playerXform))
            return;

        var alpha = 1f;
        if (comp.PulseTime > 0f)
        {
            var elapsed = comp.PulseAccumulator;
            var fadeIn = MathF.Min(PulseFadeInSeconds, comp.PulseTime * 0.1f);
            alpha = Math.Clamp(elapsed / fadeIn, 0f, 1f) * (1f - Math.Clamp(elapsed / comp.PulseTime, 0f, 1f));
        }

        // Thermal vision grants some night vision (clientside light)
        UpdateLight(player.Value, playerXform, comp.Color, alpha);
        if (alpha <= 0f)
            return;

        CollectHeat(args.MapId, args.WorldAABB, args.Viewport.GetWorldToLocalMatrix(), eye.Rotation);
        if (!_drawScene && _signatures.Count == 0)
            return;

        var cache = _targets.GetForViewport(args.Viewport, static _ => new HeatTarget());
        var size = args.Viewport.RenderTarget.Size;
        if (cache.Target?.Size != size)
        {
            cache.Target?.Dispose();
            cache.Target = _clyde.CreateRenderTarget(size,
                new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb),
                name: "thermal-heat");
        }

        _heatScale = args.Viewport.RenderScale / eye.Zoom;
        _heatHandle = args.RenderHandle;
        try
        {
            args.RenderHandle.RenderInRenderTarget(cache.Target, _drawHeat, Color.Transparent);
        }
        finally
        {
            _heatHandle = null;
        }

        var clipToNightVision = _nightVision is { GogglesEnabled: true };
        if (_nightVision is { GogglesEnabled: true } nvg)
        {
            _shader.SetParameter("NV_RADIUS", nvg.ViewCircleRadius);
            _shader.SetParameter("NV_SPACING", nvg.ViewCircleSpacing);
            _shader.SetParameter("NV_CIRCLES", nvg.ViewCircleCount);
        }

        if (_drawScene)
            _shader.SetParameter("SCREEN_TEXTURE", ScreenTexture!);

        _shader.SetParameter("HEAT_TEXTURE", cache.Target.Texture);
        _shader.SetParameter("HEAT_COLOR", new Vector3(comp.Color.R, comp.Color.G, comp.Color.B));
        _shader.SetParameter("PULSE", alpha);
        _shader.SetParameter("DRAW_SCENE", _drawScene);
        _shader.SetParameter("LENS_RADIUS", comp.IsEquipment ? comp.ViewCircleRadius : 0f);
        _shader.SetParameter("SENSOR_RESOLUTION", comp.SensorResolution);
        _shader.SetParameter("CLIP_TO_NV", clipToNightVision);

        var handle = args.WorldHandle;
        handle.UseShader(_shader);
        handle.DrawRect(args.WorldBounds, Color.White);
        handle.UseShader(null);
    }

    private void CollectHeat(MapId map, Box2 bounds, Matrix3x2 worldToViewport, Angle eyeRotation)
    {
        _signatures.Clear();
        var entities = _entity.EntityQueryEnumerator<BodyComponent, SpriteComponent, TransformComponent>();
        while (entities.MoveNext(out var uid, out var body, out var sprite, out var xform))
        {
            if (xform.MapID != map || !sprite.Visible || !body.ThermalVisibility)
                continue;

            var position = _transform.GetWorldPosition(xform);
            if (!_sprites.GetLocalBounds((uid, sprite)).Translated(position).Intersects(bounds))
                continue;

            if (_entity.HasComponent<SmokeAffectedComponent>(uid) || _container.TryGetOuterContainer(uid, xform, out _))
                continue;

            if (_entity.TryGetComponent(uid, out StealthComponent? stealth) && _stealth.GetVisibility(uid, stealth) <= 0.5f)
                continue;

            var rotation = _transform.GetWorldRotation(xform) + eyeRotation;
            _signatures.Add(new HeatSignature(uid, sprite, Vector2.Transform(position, worldToViewport), rotation));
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

    private void UpdateLight(EntityUid player, TransformComponent xform, Color color, float alpha)
    {
        if (LightRadius <= 0f)
        {
            ResetLight();
            return;
        }

        if (_lightEntity is not { } lightUid || !_entity.EntityExists(lightUid))
        {
            lightUid = _entity.SpawnAttachedTo(null, xform.Coordinates);
            _lightEntity = lightUid;
            _transform.SetParent(lightUid, player);
        }

        var light = _entity.EnsureComponent<PointLightComponent>(lightUid);
        _light.SetRadius(lightUid, LightRadius, light);
        _light.SetEnergy(lightUid, alpha, light);
        _light.SetColor(lightUid, color, light);
    }

    public void ResetLight(bool checkFirstTimePredicted = true)
    {
        if (_lightEntity == null || checkFirstTimePredicted && !_timing.IsFirstTimePredicted)
            return;

        _entity.DeleteEntity(_lightEntity);
        _lightEntity = null;
    }

    protected override void DisposeBehavior()
    {
        ResetLight(false);
        _targets.Dispose();
        _shader.Dispose();
        base.DisposeBehavior();
    }

    private sealed class HeatTarget : IDisposable
    {
        public IRenderTexture? Target;

        public void Dispose()
        {
            Target?.Dispose();
        }
    }

    private record struct HeatSignature(EntityUid Uid, SpriteComponent Sprite, Vector2 Position, Angle Rotation);
}
// Mono End
