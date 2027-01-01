using System.Numerics;
using Content.Client.Viewport;
using Content.Shared._Mono.Expeditions;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.ResourceManagement;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Physics;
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
    private OccluderSystem _occluders;
    private List<RayCastResults> _walls = new();
    private List<HeatSignature> _gogglesOnly = new();
    private VectorFont? _font;
    private (int Resolution, bool White) _lastMode;
    private string _mode = string.Empty;
    private string _resolution = string.Empty;

    internal ThermalScopeComponent? Scope;
    internal bool WhiteHot;

    private static bool IsScopeEye(IEye? eye, IEye current) => current.Position.MapId != MapId.Nullspace &&
        (eye == current || eye is ScalingViewport.ZEye { IsCurrentMap: true } level && level.Position.MapId == current.Position.MapId);

    internal Vector4 ScopeBounds(IClydeViewport viewport)
    {
        if (Scope == null || !IsScopeEye(viewport.Eye, _eye.CurrentEye))
            return Vector4.Zero;

        var cache = _targets.GetForViewport(viewport, static _ => new HeatTarget());
        return cache.ScopeFrame == _timing.CurFrame ? cache.ScopeBounds : Vector4.Zero;
    }

    private void PrepareScope(in OverlayDrawArgs args)
    {
        if (Scope is not { } scope || _eye.MainViewport is not ScalingViewport main || !main.IsWorldViewport(args.Viewport) ||
            !IsScopeEye(args.Viewport.Eye, _eye.CurrentEye) || _input.MouseScreenPosition.Window == WindowId.Invalid)
            return;

        var mouse = main.PixelToMap(_input.MouseScreenPosition.Position);
        if (mouse.MapId != args.MapId)
            return;

        var point = Vector2.Transform(mouse.Position, args.Viewport.GetWorldToLocalMatrix());
        var size = args.Viewport.RenderTarget.Size;
        if (point.X < 0 || point.Y < 0 || point.X >= size.X || point.Y >= size.Y)
            return;

        var cache = _targets.GetForViewport(args.Viewport, static _ => new HeatTarget());
        var center = new Vector2(MathF.Floor(point.X) + 0.5f, size.Y - MathF.Floor(point.Y) - 0.5f);
        var lens = Vector2.Clamp((Vector2) scope.Size * (size.Y * 0.001f), Vector2.One, size);
        cache.LensSize = new Vector2i((int) lens.X | 1, (int) lens.Y | 1);
        cache.ScopeBounds = new Vector4(center, cache.LensSize.X * 0.5f + 4f, cache.LensSize.Y * 0.5f + 4f);
        cache.ScopeFrame = _timing.CurFrame;
    }

    private bool VisibleToSight(ThermalScopeComponent scope, MapCoordinates user, MapId map, Vector2 target)
    {
        if (user.MapId != map)
            return false;

        var delta = user.Position - target;
        var distance = delta.Length();
        if (distance < 0.001f)
            return true;

        var ray = new Ray(target, delta / distance);
        if (scope.MaxWalls <= 0 || distance > scope.WallRange)
            return _occluders.IntersectRay(map, ray, distance) == null;

        _occluders.IntersectRay(_walls, map, ray, distance);
        if (_walls.Count == 0)
            return true;
        if (_walls.Count > scope.MaxWalls)
            return false;

        foreach (var wall in _walls)
        {
            if (wall.Distance <= scope.WallProximity)
                return true;
        }

        return false;
    }

    private void DrawScope(in OverlayDrawArgs args, HeatTarget cache)
    {
        if (Scope is not { } scope || ScreenTexture == null || args.Viewport.Eye is not { } eye)
            return;

        var viewport = args.Viewport.RenderTarget.Size;
        var center = new Vector2(cache.ScopeBounds.X, cache.ScopeBounds.Y);
        var origin = new Vector2(center.X, viewport.Y - center.Y) - (Vector2) cache.LensSize * 0.5f;
        var shared = Comp != null && GetPulseOpacity(Comp) > 0f;
        var size = shared ? viewport : cache.LensSize;
        var offset = shared ? Vector2.Zero : origin;
        var lens = Box2.FromDimensions(origin - offset, cache.LensSize);
        var heat = RenderHeat(args, cache, eye, size, offset, lens);
        _scopeShader ??= _prototypes.Index(ScopeShader).InstanceUnique();
        _scopeShader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
        _scopeShader.SetParameter("HEAT_TEXTURE", heat.Texture);
        _scopeShader.SetParameter("CENTER", center);
        _scopeShader.SetParameter("LENS_SIZE", (Vector2) cache.LensSize);
        _scopeShader.SetParameter("SHARED_HEAT", shared);
        _scopeShader.SetParameter("SENSOR_RESOLUTION", scope.SensorResolution);
        _scopeShader.SetParameter("WHITE_HOT", WhiteHot);
        _scopeShader.SetParameter("SCOPE_COLOR", scope.Color);
        _scopeShader.SetParameter("CHEVRON", scope.Reticle == ScopeReticle.Chevron);
        var handle = args.WorldHandle;
        handle.UseShader(_scopeShader);
        handle.DrawRect(args.WorldBounds, Color.White);
        handle.UseShader(null);

        if (shared && _gogglesOnly.Count > 0)
        {
            (_signatures, _gogglesOnly) = (_gogglesOnly, _signatures);
            PaintHeat(args, heat, null);
        }
    }

    private void DrawReadout(in OverlayDrawArgs args)
    {
        if (args.ViewportControl is not { } control || Scope is not { } scope)
            return;

        if (_lastMode != (scope.SensorResolution, WhiteHot))
        {
            _lastMode = (scope.SensorResolution, WhiteHot);
            _mode = Loc.GetString(WhiteHot ? "thermal-color-white-hot" : "thermal-color-black-hot");
            _resolution = scope.SensorResolution.ToString();
        }

        _font ??= new VectorFont(_resources.GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 11);
        var screen = args.ScreenHandle;
        var bounds = ScopeBounds(args.Viewport);
        var center = new Vector2(bounds.X, args.Viewport.RenderTarget.Size.Y - bounds.Y);
        var matrix = control.GetLocalToScreenMatrix();
        var left = Vector2.Transform(center + new Vector2(4 - bounds.Z, 4 - bounds.W), matrix);
        var right = Vector2.Transform(center + new Vector2(bounds.Z - 4, 4 - bounds.W), matrix);
        var width = screen.GetDimensions(_font, _resolution, 1f).X;
        var color = WhiteHot ? scope.Color : Color.Black;
        var shadow = WhiteHot ? Color.Black : scope.Color;
        var modePos = new Vector2(MathF.Round(left.X) + 10, MathF.Round(left.Y) + 21);
        var resolutionPos = new Vector2(MathF.Round(right.X - width) - 10, modePos.Y);
        screen.DrawString(_font, modePos + Vector2.One, _mode, shadow);
        screen.DrawString(_font, resolutionPos + Vector2.One, _resolution, shadow);
        screen.DrawString(_font, modePos, _mode, color);
        screen.DrawString(_font, resolutionPos, _resolution, color);
    }
}
