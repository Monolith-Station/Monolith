using System.Numerics;
using System.Runtime.InteropServices;
using Content.Client.Explosion;
using Content.Shared.Explosion.Components;
using Content.Shared._Mono.Explosion;
using Robust.Client.Graphics;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Explosion;

internal sealed class ExplosionShockwaveOverlay : Overlay
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ILightManager _lighting = default!;
    [Dependency] private IConfigurationManager _config = default!;

    private const int BlastLimit = 4;
    private const int TileLimit = 1536;
    private static ProtoId<ShaderPrototype> ShaderId = "MonoExplosionShockwave";
    private static ProtoId<ExplosionShockwaveProfilePrototype> ProfileId = "Default";
    private SharedAppearanceSystem _appearance;
    private SharedTransformSystem _transform;
    private ShaderInstance[] _shaders = new ShaderInstance[BlastLimit];
    private List<DrawVertexUV2DColor> _vertices = new(768);
    private HashSet<Vector2i> _tiles = new();
    private List<Wave> _waves = new(BlastLimit);

    public override OverlaySpace Space => OverlaySpace.WorldSpace;
    public override bool RequestScreenTexture => true;

    public ExplosionShockwaveOverlay(SharedAppearanceSystem appearance)
    {
        IoCManager.InjectDependencies(this);
        _appearance = appearance;
        _transform = _entities.System<SharedTransformSystem>();
        ZIndex = -100;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        _vertices.Clear();
        _waves.Clear();
        var profile = _prototypes.Index(ProfileId);
        if (profile.Strength <= 0f)
            return false;

        var query = _entities.EntityQueryEnumerator<ExplosionVisualsComponent, ExplosionVisualsTexturesComponent>();
        var xforms = _entities.GetEntityQuery<TransformComponent>();
        while (_waves.Count < BlastLimit && query.MoveNext(out var uid, out var visuals, out var textures))
        {
            if (textures.ClassicGraphics || visuals.Epicenter.MapId != args.MapId || visuals.Intensity.Count == 0 ||
                !_appearance.TryGetData(uid, ExplosionAppearanceData.Progress, out int index) || index < 0)
                continue;

            index = Math.Min(index, visuals.Intensity.Count - 1);
            var age = (float) (_timing.CurTime - textures.FrontStart).TotalSeconds;
            var scale = Math.Clamp((textures.Radius - 4f) / 14f, 0f, 1f);
            var expandTime = MathHelper.Lerp(profile.SmallExpansion, profile.LargeExpansion, scale);
            var envelope = 1f - Math.Clamp((age - expandTime * 0.65f) / MathF.Max(profile.Falloff, 0.01f), 0f, 1f);
            if (age < 0f || envelope <= 0f)
                continue;

            var expansion = Math.Clamp(age / MathF.Max(expandTime, 0.01f), 0f, 1f);
            var progress = (index + 1f) / visuals.Intensity.Count;
            var front = textures.Radius * MathF.Min(progress + 0.06f, expansion * (2f - expansion));
            var width = MathF.Max(0.05f, profile.Width) * (1f + scale * 0.5f);
            if (!args.WorldAABB.Intersects(Box2.CenteredAround(visuals.Epicenter.Position, new Vector2(2f * (front + width + 2f)))))
                continue;

            var start = _vertices.Count;
            foreach (var (gridUid, tiles) in visuals.Tiles)
            {
                if (!_entities.TryGetComponent(gridUid, out MapGridComponent? grid) || !xforms.TryComp(gridUid, out var xform))
                    continue;

                var (_, _, world, inverse) = _transform.GetWorldPositionRotationMatrixWithInv(xform, xforms);
                var origin = textures.FrontOrigins.TryGetValue(gridUid, out var local)
                    ? local
                    : Vector2.Transform(visuals.Epicenter.Position, inverse);
                Collect(args.WorldBounds, world, inverse, origin, grid.TileSize, tiles, index, front, width);
            }

            if (visuals.SpaceTiles != null && Matrix3x2.Invert(visuals.SpaceMatrix, out var invSpace))
            {
                var origin = Vector2.Transform(visuals.Epicenter.Position, invSpace);
                Collect(args.WorldBounds, visuals.SpaceMatrix, invSpace, origin, visuals.SpaceTileSize,
                    visuals.SpaceTiles, index, front, width);
            }

            if (_vertices.Count > start)
                _waves.Add(new Wave(start, _vertices.Count - start, front, width, profile.Strength * envelope * (0.55f + 0.45f * scale)));
            if (_vertices.Count >= TileLimit * 6)
                break;
        }
        return _waves.Count != 0;
    }

    private void Collect(Box2Rotated bounds, Matrix3x2 world, Matrix3x2 inverse, Vector2 origin, float size,
        Dictionary<int, List<Vector2i>> tiles, int index, float front, float width)
    {
        _tiles.Clear();
        var visible = inverse.TransformBox(bounds).Enlarged(size * 2);
        var padding = width * 2f + size * 2f;
        var inner = MathF.Max(0f, front - padding);
        var outer = front + padding;
        var budget = TileLimit - _vertices.Count / 6;
        for (var i = index; i >= 0 && _tiles.Count < budget; i--)
        {
            if (!tiles.TryGetValue(i, out var ring))
                continue;

            foreach (var tile in ring)
            {
                var center = (tile + Vector2Helpers.Half) * size;
                var distance = Vector2.DistanceSquared(center, origin);
                if (distance < inner * inner || distance > outer * outer || !visible.Contains(center))
                    continue;

                _tiles.Add(tile);
                if (_tiles.Count >= budget)
                    break;
            }
        }

        var right = new Vector2i(1, 0);
        var up = new Vector2i(0, 1);
        foreach (var tile in _tiles)
        {
            var p = tile * size;
            var dx = new Vector2(size, 0f);
            var dy = new Vector2(0f, size);
            var edges = new Color(_tiles.Contains(tile - right) ? 0f : 1f, _tiles.Contains(tile + right) ? 0f : 1f,
                _tiles.Contains(tile - up) ? 0f : 1f, _tiles.Contains(tile + up) ? 0f : 1f);
            var a = Vertex(p, Vector2.Zero, edges);
            var b = Vertex(p + dx, Vector2.UnitX, edges);
            var c = Vertex(p + dx + dy, Vector2.One, edges);
            var d = Vertex(p + dy, Vector2.UnitY, edges);
            _vertices.Add(a);
            _vertices.Add(b);
            _vertices.Add(c);
            _vertices.Add(a);
            _vertices.Add(c);
            _vertices.Add(d);
        }

        DrawVertexUV2DColor Vertex(Vector2 point, Vector2 corners, Color edges)
        {
            return new DrawVertexUV2DColor(Vector2.Transform(point, world), point - origin, edges) { UV2 = corners };
        }
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        var eye = args.Viewport.Eye;
        var mask = eye is { DrawFov: true, DrawLight: true } && _lighting.Enabled && _lighting.DrawHardFov &&
                   _entities.TryGetComponent(args.MapUid, out MapComponent? map) && map.LightingEnabled;
        if (!Color.TryParse(_config.GetCVar(CVars.RenderFOVColor), out var occluded))
            occluded = Color.Black;

        var handle = args.WorldHandle;
        for (var i = 0; i < _waves.Count; i++)
        {
            var wave = _waves[i];
            var shader = _shaders[i] ??= _prototypes.Index(ShaderId).InstanceUnique();
            shader.StencilTestEnabled = mask;
            shader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
            shader.SetParameter("fov_color", occluded);
            shader.SetParameter("mask_fov", mask);
            shader.SetParameter("front", wave.Front);
            shader.SetParameter("width", wave.Width);
            shader.SetParameter("strength", wave.Strength);
            handle.UseShader(shader);
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White, CollectionsMarshal.AsSpan(_vertices).Slice(wave.Start, wave.Count));
        }
        handle.UseShader(null);
    }

    protected override void DisposeBehavior()
    {
        foreach (var shader in _shaders)
            shader?.Dispose();
    }

    private record struct Wave(int Start, int Count, float Front, float Width, float Strength);
}
