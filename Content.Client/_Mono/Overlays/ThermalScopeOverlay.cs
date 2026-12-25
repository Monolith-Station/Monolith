using System.Numerics;
using Content.Shared._Mono.Expeditions;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.ResourceManagement;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._White.Overlays;

public sealed partial class ThermalVisionOverlay
{
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private IGameTiming _timing = default!;

    private static ProtoId<ShaderPrototype> ScopeShader = "ThermalScope";
    private ShaderInstance? _scopeShader;
    private VectorFont? _font;
    private Vector2 _center;
    private Vector2? _readoutOrigin;
    private Vector2i _lensSize;
    private (int Resolution, bool White) _lastMode;
    private string _mode = string.Empty;
    private string _resolution = string.Empty;

    internal ThermalScopeComponent? Scope;
    internal bool WhiteHot;

    internal Vector4 ScopeBounds(IClydeViewport viewport)
    {
        if (Scope == null)
            return Vector4.Zero;

        var cache = _targets.GetForViewport(viewport, static _ => new HeatTarget());
        return cache.ScopeFrame == _timing.CurFrame ? cache.ScopeBounds : Vector4.Zero;
    }

    private bool PrepareScope(in OverlayDrawArgs args)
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

    private void DrawScope(in OverlayDrawArgs args, HeatTarget cache)
    {
        if (Scope is not { } scope || ScreenTexture == null || args.Viewport.Eye is not { } eye)
            return;

        var viewport = args.Viewport.RenderTarget.Size;
        _lensSize = (Vector2i) Vector2.Clamp((Vector2) scope.Size * (viewport.Y * 0.001f), Vector2.One, viewport);
        var origin = _center - (Vector2) _lensSize * 0.5f;
        var shared = Comp != null && GetPulseOpacity(Comp) > 0f;
        var size = shared ? viewport : _lensSize;
        var offset = shared ? Vector2.Zero : origin;
        _readoutOrigin = scope.Readout ? origin - offset : null;
        var heat = RenderHeat(args, cache, eye, size, offset);
        var center = new Vector2(_center.X, viewport.Y - _center.Y);
        _scopeShader ??= _prototypes.Index(ScopeShader).InstanceUnique();
        _scopeShader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
        _scopeShader.SetParameter("HEAT_TEXTURE", heat.Texture);
        _scopeShader.SetParameter("CENTER", center);
        _scopeShader.SetParameter("LENS_SIZE", (Vector2) _lensSize);
        _scopeShader.SetParameter("SHARED_HEAT", shared);
        _scopeShader.SetParameter("SENSOR_RESOLUTION", scope.SensorResolution);
        _scopeShader.SetParameter("WHITE_HOT", WhiteHot);
        _scopeShader.SetParameter("SCOPE_COLOR", scope.Color);
        _scopeShader.SetParameter("READOUT", scope.Readout);
        _scopeShader.SetParameter("CHEVRON", scope.Reticle == ScopeReticle.Chevron);
        var handle = args.WorldHandle;
        handle.UseShader(_scopeShader);
        handle.DrawRect(args.WorldBounds, Color.White);
        handle.UseShader(null);
        cache.ScopeBounds = new Vector4(center, _lensSize.X * 0.5f + 4f, _lensSize.Y * 0.5f + 4f);
        cache.ScopeFrame = _timing.CurFrame;
    }

    private void DrawReadout()
    {
        if (_readoutOrigin is not { } origin || Scope is not { } scope)
            return;

        if (_lastMode != (scope.SensorResolution, WhiteHot))
        {
            _lastMode = (scope.SensorResolution, WhiteHot);
            _mode = Loc.GetString(WhiteHot ? "thermal-color-white-hot" : "thermal-color-black-hot");
            _resolution = scope.SensorResolution.ToString();
        }

        _font ??= new VectorFont(_resources.GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 8);
        var screen = _heatHandle!.DrawingHandleScreen;
        screen.SetTransform(Matrix3x2.Identity);
        screen.DrawString(_font, origin + new Vector2(8, 16), _mode);
        screen.DrawString(_font, origin + new Vector2(_lensSize.X - 32, 16), _resolution);
    }
}
