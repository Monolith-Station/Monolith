using System.Numerics;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._Mono.Crocus;
using Content.Shared.Weather;
using Robust.Client.Graphics;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Crocus;

public sealed partial class CrocusCloudSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private CESharedZLevelsSystem _zLevels = default!;
    [Dependency] private EntityQuery<CEZMapComponent> _levels = default!;
    [Dependency] private EntityQuery<CrocusCloudComponent> _clouds = default!;

    internal static ProtoId<ShaderPrototype> CloudShader = "CEZClouds";
    private ShaderInstance? _shadowShader;
    private ShaderInstance? _fogShader;
    private EntityUid _network;
    private TimeSpan _changedAt;
    private Vector2 _previous;
    private Vector2 _target;
    private EntityUid _deck;
    private Color _previousTint;
    private Color _tint;

    public override void Shutdown()
    {
        _shadowShader?.Dispose();
        _fogShader?.Dispose();
        base.Shutdown();
    }

    private Entity<CrocusCloudComponent>? GetClouds(EntityUid map, out int depth)
    {
        depth = 0;
        if (!_levels.TryComp(map, out var level) &&
            (!TryComp<CEZTransitMapComponent>(map, out var transit) || !_levels.TryComp(transit.LowerMap, out level)))
            return null;

        depth = level.Depth;
        return _clouds.TryComp(level.NetworkUid, out var clouds) ? (level.NetworkUid, clouds) : null;
    }

    internal EntityUid? GetDeckMap(EntityUid map)
    {
        return GetClouds(map, out var depth) is { } clouds &&
               _zLevels.TryMapOffset(map, clouds.Comp.Level - depth, out var deck) ? deck.Owner : null;
    }

    internal bool CanDrawWeather(EntityUid map, out Entity<CEZCloudLayerComponent>? fog)
    {
        fog = null;
        if (GetClouds(map, out var depth) is not { } clouds)
            return true;

        if (depth >= clouds.Comp.Level)
            return false;

        if (depth > 0 && depth == clouds.Comp.Level - 1 &&
            _zLevels.TryMapUp(map, out var deck) && TryComp<CEZCloudLayerComponent>(deck, out var layer))
            fog = (deck.Owner, layer);

        return true;
    }

    internal void DrawFog(in OverlayDrawArgs args, Entity<CEZCloudLayerComponent> deck, ProtoId<ShaderPrototype> stencil)
    {
        if (_fogShader == null)
        {
            _fogShader = _prototypes.Index(CloudShader).InstanceUnique();
            _fogShader.Stencil = _prototypes.Index(stencil).Instance().Stencil;
            _fogShader.SetParameter("WISP", 0.15f);
        }

        ConfigureDeck(_fogShader, args.Viewport, deck.Owner, deck.Comp.CloudColor);
        args.WorldHandle.UseShader(_fogShader);
        args.WorldHandle.DrawRect(args.WorldBounds, Color.White);
        args.WorldHandle.UseShader(null);
    }

    public void DrawShadow(EntityUid map, DrawingHandleWorld handle, Vector2i size, Matrix3x2 worldToLocal, Color ambient)
    {
        if (GetClouds(map, out var depth) is not { } clouds || depth < 0 || depth >= clouds.Comp.Level)
            return;

        var daylight = Daylight(ambient);
        if (daylight <= 0f)
            return;

        var front = GetFront(clouds);
        front.Y *= daylight;
        if (front.X <= 0f || front.Y <= 0f)
            return;

        _shadowShader ??= _prototypes.Index(CloudShader).InstanceUnique();
        if (!TrySetPattern(_shadowShader, worldToLocal, front))
            return;

        handle.SetTransform(Matrix3x2.Identity);
        handle.UseShader(_shadowShader);
        handle.DrawRect(new Box2(Vector2.Zero, size), Color.White);
        handle.UseShader(null);
    }

    internal bool TryConfigureLightMask(ShaderInstance shader, EntityUid map, Matrix3x2 worldToMask, float overlap)
    {
        return GetClouds(map, out var depth) is { } clouds && depth == clouds.Comp.Level &&
               TrySetPattern(shader, worldToMask, new Vector2(GetFront(clouds).X, overlap));
    }

    public void ConfigureDeck(ShaderInstance shader, IClydeViewport viewport, EntityUid map, Color color)
    {
        var tint = new Vector3(color.R, color.G, color.B);
        if (GetClouds(map, out var depth) is not { } clouds || depth != clouds.Comp.Level ||
            !TrySetPattern(shader, viewport.GetWorldToLocalMatrix(), new Vector2(GetFront(clouds).X, 0f)))
        {
            shader.SetParameter("FRONT", new Vector2(-1f, 0f));
        }
        else
        {
            if (_deck != map || _tint != color)
            {
                _previousTint = _deck == map ? _tint : color;
                _deck = map;
                _tint = color;
            }

            var camera = viewport.Eye is { } eye ? eye.Position.Position + eye.Offset : Vector2.Zero;
            var drift = new Vector2(0.24f, 0.055f) * (float) _timing.CurTime.TotalSeconds;
            shader.SetParameter("WISP_OFFSET", camera * 0.16f - drift);

            var current = Color.InterpolateBetween(_previousTint, _tint, FrontProgress());
            tint = new Vector3(current.R, current.G, current.B);
            if (TryComp<MapLightComponent>(map, out var light))
                tint *= 0.1f + 0.9f * Daylight(light.AmbientLightColor);
        }

        shader.SetParameter("CLOUD_COLOR", tint);
    }

    private static float Daylight(Color ambient) => Math.Clamp((ambient.G - 0.08f) / 0.45f, 0f, 1f);

    private Vector2 GetFront(Entity<CrocusCloudComponent> clouds)
    {
        var target = new Vector2(clouds.Comp.Cover, clouds.Comp.Shadow);
        if (_network != clouds.Owner || _changedAt != clouds.Comp.ChangedAt)
        {
            _previous = _network == clouds.Owner ? _target : target;
            _network = clouds.Owner;
            _changedAt = clouds.Comp.ChangedAt;
            _target = target;
        }

        return Vector2.Lerp(_previous, target, FrontProgress());
    }

    private float FrontProgress()
    {
        return Math.Clamp((float) ((_timing.CurTime - _changedAt) / WeatherComponent.StartupTime), 0f, 1f);
    }

    private bool TrySetPattern(ShaderInstance shader, Matrix3x2 worldToLocal, Vector2 front)
    {
        if (!Matrix3x2.Invert(worldToLocal, out var world))
            return false;

        world.Translation -= new Vector2(0.36f, 0.12f) * (float) _timing.CurTime.TotalSeconds;
        shader.SetParameter("CLOUD_WORLD", world);
        shader.SetParameter("FRONT", front);
        return true;
    }
}
