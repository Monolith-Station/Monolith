using System.Numerics;
using Content.Client.Stealth;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Stealth.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Overlays;

public sealed partial class ThermalScopeOverlay : Overlay
{
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IResourceCache _resources = default!;

    private static ProtoId<ShaderPrototype> Shader = "ThermalScope";
    private TransformSystem _transform;
    private SpriteSystem _sprites;
    private StealthSystem _stealth;
    private ContainerSystem _containers;
    private IRenderTexture? _heat;
    private ShaderInstance? _shader;
    private VectorFont? _font;
    private Action _drawHeat;
    private IRenderHandle? _handle;
    private List<Signature> _signatures = new();
    private Vector2 _scale;
    private Vector2 _center;
    private (int Resolution, bool White) _lastMode;
    private string _mode = string.Empty;
    private string _resolution = string.Empty;

    public ThermalScopeComponent? Scope;
    public bool WhiteHot;
    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;
    public override bool RequestScreenTexture => Scope != null;

    public ThermalScopeOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transform = _entities.System<TransformSystem>();
        _sprites = _entities.System<SpriteSystem>();
        _stealth = _entities.System<StealthSystem>();
        _containers = _entities.System<ContainerSystem>();
        _drawHeat = DrawHeat;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (Scope == null || args.Viewport.Eye != _eye.CurrentEye || _input.MouseScreenPosition.Window == WindowId.Invalid)
            return false;

        var mouse = _eye.PixelToMap(_input.MouseScreenPosition);
        if (mouse.MapId != args.MapId)
            return false;

        _center = Vector2.Transform(mouse.Position, args.Viewport.GetWorldToLocalMatrix());
        var size = args.Viewport.RenderTarget.Size;
        return _center.X >= 0 && _center.Y >= 0 && _center.X < size.X && _center.Y < size.Y;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (Scope is not { } scope || ScreenTexture == null || args.Viewport.Eye is not { } eye)
            return;

        var height = args.Viewport.RenderTarget.Size.Y;
        var size = (Vector2i) Vector2.Clamp((Vector2) scope.Size * (height * 0.001f), Vector2.One, (Vector2) args.Viewport.RenderTarget.Size);
        if (_heat?.Size != size)
        {
            _heat?.Dispose();
            _heat = _clyde.CreateRenderTarget(size, new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb),
                name: "scope-heat");
        }

        var origin = _center - (Vector2) size * 0.5f;
        var matrix = args.Viewport.GetWorldToLocalMatrix();
        var bounds = new Box2(origin, origin + size);
        _signatures.Clear();
        var bodies = _entities.EntityQueryEnumerator<BodyComponent, SpriteComponent, TransformComponent>();
        while (bodies.MoveNext(out var uid, out var body, out var sprite, out var xform))
        {
            if (xform.MapID != args.MapId || !body.ThermalVisibility || !sprite.Visible)
                continue;

            var position = _transform.GetWorldPosition(xform);
            if (!matrix.TransformBox(_sprites.GetLocalBounds((uid, sprite)).Translated(position)).Intersects(bounds) ||
                _entities.HasComponent<SmokeAffectedComponent>(uid) || _containers.TryGetOuterContainer(uid, xform, out _) ||
                _entities.TryGetComponent(uid, out StealthComponent? stealth) && _stealth.GetVisibility(uid, stealth) <= 0.5f)
                continue;

            _signatures.Add(new Signature(uid, sprite, Vector2.Transform(position, matrix) - origin,
                _transform.GetWorldRotation(xform) + eye.Rotation));
        }

        _handle = args.RenderHandle;
        _scale = args.Viewport.RenderScale / eye.Zoom;
        try
        {
            args.RenderHandle.RenderInRenderTarget(_heat, _drawHeat, Color.Transparent);
        }
        finally
        {
            _handle = null;
            _signatures.Clear();
        }

        _shader ??= _prototypes.Index(Shader).InstanceUnique();
        _shader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
        _shader.SetParameter("HEAT_TEXTURE", _heat.Texture);
        _shader.SetParameter("CENTER", new Vector2(_center.X, height - _center.Y));
        _shader.SetParameter("LENS_SIZE", (Vector2) size);
        _shader.SetParameter("CELL", MathF.Max(1f, height / (float) Math.Max(1, scope.SensorResolution)));
        _shader.SetParameter("WHITE_HOT", WhiteHot);
        _shader.SetParameter("READOUT", scope.Readout);
        _shader.SetParameter("CHEVRON", scope.Reticle == ScopeReticle.Chevron);
        var handle = args.WorldHandle;
        handle.UseShader(_shader);
        handle.DrawRect(args.WorldBounds, Color.White);
        handle.UseShader(null);
    }

    private void DrawHeat()
    {
        var screen = _handle!.DrawingHandleScreen;
        screen.SetTransform(Matrix3x2.Identity);
        foreach (var signature in _signatures)
        {
            _handle.DrawEntity(signature.Uid, signature.Position, _scale, signature.Rotation,
                overrideDirection: signature.Sprite.EnableDirectionOverride ? signature.Sprite.DirectionOverride : null,
                sprite: signature.Sprite);
        }

        if (Scope is not { Readout: true } scope || _heat == null)
            return;

        if (_lastMode != (scope.SensorResolution, WhiteHot))
        {
            _lastMode = (scope.SensorResolution, WhiteHot);
            _mode = Loc.GetString(WhiteHot ? "thermal-scope-whot" : "thermal-scope-bhot");
            _resolution = scope.SensorResolution.ToString();
        }

        _font ??= new VectorFont(_resources.GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 8);
        screen.SetTransform(Matrix3x2.Identity);
        screen.DrawString(_font, new Vector2(8, 16), _mode);
        screen.DrawString(_font, new Vector2(_heat.Size.X - 32, 16), _resolution);
    }

    protected override void DisposeBehavior()
    {
        _heat?.Dispose();
        _shader?.Dispose();
        base.DisposeBehavior();
    }

    private record struct Signature(EntityUid Uid, SpriteComponent Sprite, Vector2 Position, Angle Rotation);
}
