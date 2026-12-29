using System.Numerics;
using Content.Client._Mono.Explosion;
using Content.Shared.Explosion.Components;
using JetBrains.Annotations;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random; // Mono
using Robust.Shared.Timing;

namespace Content.Client.Explosion;

// Mono
[UsedImplicitly]
public sealed partial class ExplosionOverlay : Overlay
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!; // Mono
    [Dependency] private IEntityManager _entMan = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    private SharedTransformSystem _transformSystem;
    private SharedAppearanceSystem _appearance;
    private ExplosionFront _front;
    private const string FireShaderId = "unshaded";
    private ShaderInstance _fireShader;
    private List<(Vector2i Tile, Texture[] Frames)> _fire = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public ExplosionOverlay(SharedAppearanceSystem appearanceSystem)
    {
        IoCManager.InjectDependencies(this);
        _transformSystem = _entMan.System<SharedTransformSystem>();
        _appearance = appearanceSystem;
        _front = new ExplosionFront(_proto);
        _fireShader = _proto.Index<ShaderPrototype>(FireShaderId).Instance();
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        _front.BeginFrame(args.Viewport.Eye?.Rotation ?? Angle.Zero);
        var xforms = _entMan.GetEntityQuery<TransformComponent>();
        var query = _entMan.EntityQueryEnumerator<ExplosionVisualsComponent, ExplosionVisualsTexturesComponent>();
        while (query.MoveNext(out var uid, out var visuals, out var textures))
        {
            if (visuals.Epicenter.MapId != args.MapId || visuals.Intensity.Count == 0 ||
                !_appearance.TryGetData(uid, ExplosionAppearanceData.Progress, out int index))
                continue;

            index = Math.Min(index, visuals.Intensity.Count - 1);
            if (textures.Cooling >= 1f)
                continue;

            ShaderInstance? shader = null;
            foreach (var (gridId, tiles) in visuals.Tiles)
            {
                if (!_entMan.TryGetComponent(gridId, out MapGridComponent? grid))
                    continue;

                var xform = xforms.GetComponent(gridId);
                var (_, _, world, inverse) = _transformSystem.GetWorldPositionRotationMatrixWithInv(xform, xforms);
                if (!textures.FrontOrigins.TryGetValue(gridId, out var origin))
                    textures.FrontOrigins[gridId] = origin = Vector2.Transform(visuals.Epicenter.Position, inverse);
                DrawLayer(handle, args.WorldBounds, world, inverse, origin, grid.TileSize, tiles, index,
                    visuals, textures, ref shader);
            }

            if (visuals.SpaceTiles != null && Matrix3x2.Invert(visuals.SpaceMatrix, out var invSpace))
            {
                var origin = Vector2.Transform(visuals.Epicenter.Position, invSpace);
                DrawLayer(handle, args.WorldBounds, visuals.SpaceMatrix, invSpace, origin, visuals.SpaceTileSize,
                    visuals.SpaceTiles, index, visuals, textures, ref shader);
            }
        }
        handle.SetTransform(Matrix3x2.Identity);
        handle.UseShader(null);
    }

    private void DrawLayer(DrawingHandleWorld handle, Box2Rotated bounds, Matrix3x2 world, Matrix3x2 inverse,
        Vector2 origin, ushort size, Dictionary<int, List<Vector2i>> tiles, int index,
        ExplosionVisualsComponent visuals, ExplosionVisualsTexturesComponent textures, ref ShaderInstance? shader)
    {
        var visible = inverse.TransformBox(bounds).Enlarged(size * 2);
        var classic = textures.ClassicGraphics; // Mono
        if (classic)
        {
            handle.SetTransform(world);
            handle.UseShader(_fireShader);
        }
        var fireWeight = textures.FireStrength * Math.Clamp((textures.Radius - 4f) / 14f, 0f, 1f);
        _fire.Clear();
        var any = false;
        for (var i = 0; i <= index; i++)
        {
            if (!tiles.TryGetValue(i, out var ring))
                continue;
            Texture[]? frames = null;
            if ((classic || fireWeight > 0) && textures.FireFrames.Count > 0)
            {
                var state = Math.Min((int) (visuals.Intensity[i] / textures.IntensityPerState), textures.FireFrames.Count - 1);
                frames = textures.FireFrames[state];
            }
            foreach (var tile in ring)
            {
                var center = (tile + Vector2Helpers.Half) * size;
                if (!visible.Contains(center))
                    continue;
                if (classic)
                {
                    if (frames is { Length: > 0 })
                        handle.DrawTextureRect(_random.Pick(frames), Box2.CenteredAround(center, new Vector2(size)), textures.FireColor);
                    continue;
                }
                _front.AddTile(tile);
                if (frames is { Length: > 0 })
                    _fire.Add((tile, frames));
                any = true;
            }
        }
        if (!any)
            return;

        handle.SetTransform(world);
        var age = (float) (_timing.CurTime - textures.FrontStart).TotalSeconds;
        var progress = (index + 1f) / visuals.Intensity.Count;
        if (_fire.Count > 0)
        {
            handle.UseShader(_fireShader);
            var frame = (int) (age * 18);
            var opacity = 0.58f * fireWeight * Math.Clamp(age * 16f, 0f, 1f);
            var tint = textures.FireColor is { } color ? Color.InterpolateBetween(color, Color.Gray, 0.32f) : new Color(235, 139, 65);
            var coreRadius = textures.Radius * Math.Min(progress, 1f - MathF.Pow(1f - Math.Min(age / 0.2f, 1f), 2f));
            foreach (var (tile, frames) in _fire)
            {
                if (!_front.IsInterior(tile))
                    continue;
                var center = (tile + Vector2Helpers.Half) * size;
                var edge = Math.Clamp((0.55f * coreRadius - Vector2.Distance(center, origin)) / MathF.Max(2f, coreRadius * 0.28f), 0f, 1f);
                if (edge <= 0f)
                    continue;
                edge *= edge * (3f - 2f * edge);
                var texture = frames[frame % frames.Length];
                handle.DrawTextureRect(texture, Box2.CenteredAround(center, new Vector2(size)), tint.WithAlpha(tint.A * opacity * edge));
            }
        }

        shader ??= _front.BeginBlast(age, textures.Cooling, progress, textures.Radius, textures.FireStrength, textures.FireColor);
        handle.UseShader(shader);
        _front.Draw(handle, origin, size, world);
    }

    protected override void DisposeBehavior()
    {
        _front.Dispose();
        base.DisposeBehavior();
    }
}
