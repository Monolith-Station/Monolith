using System.Numerics;
using Content.Client._Mono.Explosion;
using Content.Shared.Explosion.Components;
using JetBrains.Annotations;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client.Explosion;

// Mono
[UsedImplicitly]
public sealed partial class ExplosionOverlay : Overlay
{
    [Dependency] private IGameTiming _timing = default!;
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
        _front.BeginFrame();
        var xforms = _entMan.GetEntityQuery<TransformComponent>();
        var query = _entMan.EntityQueryEnumerator<ExplosionVisualsComponent, ExplosionVisualsTexturesComponent>();
        while (query.MoveNext(out var uid, out var visuals, out var textures))
        {
            if (visuals.Epicenter.MapId != args.MapId || visuals.Intensity.Count == 0 ||
                !_appearance.TryGetData(uid, ExplosionAppearanceData.Progress, out int index))
                continue;

            var last = visuals.Intensity.Count - 1;
            index = Math.Min(index, last);
            if (index == last)
                textures.Finished ??= _timing.CurTime;
            var cooling = (float) (_timing.CurTime - (textures.Finished ?? _timing.CurTime)).TotalSeconds;
            if (cooling >= 1f)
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
                    visuals, textures, cooling, ref shader);
            }

            if (visuals.SpaceTiles != null && Matrix3x2.Invert(visuals.SpaceMatrix, out var invSpace))
            {
                var origin = Vector2.Transform(visuals.Epicenter.Position, invSpace);
                DrawLayer(handle, args.WorldBounds, visuals.SpaceMatrix, invSpace, origin, visuals.SpaceTileSize,
                    visuals.SpaceTiles, index, visuals, textures, cooling, ref shader);
            }
        }
        handle.SetTransform(Matrix3x2.Identity);
        handle.UseShader(null);
    }

    private void DrawLayer(DrawingHandleWorld handle, Box2Rotated bounds, Matrix3x2 world, Matrix3x2 inverse,
        Vector2 origin, ushort size, Dictionary<int, List<Vector2i>> tiles, int index,
        ExplosionVisualsComponent visuals, ExplosionVisualsTexturesComponent textures, float cooling, ref ShaderInstance? shader)
    {
        var visible = inverse.TransformBox(bounds).Enlarged(size * 2);
        var fireWeight = Math.Clamp((textures.Radius - 4f) / 14f, 0f, 1f);
        _fire.Clear();
        var any = false;
        for (var i = 0; i <= index; i++)
        {
            if (!tiles.TryGetValue(i, out var ring))
                continue;
            Texture[]? frames = null;
            if (fireWeight > 0 && textures.FireFrames.Count > 0)
            {
                var state = Math.Min((int) (visuals.Intensity[i] / textures.IntensityPerState), textures.FireFrames.Count - 1);
                frames = textures.FireFrames[state];
            }
            foreach (var tile in ring)
            {
                if (!visible.Contains((tile + Vector2Helpers.Half) * size))
                    continue;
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
        if (_fire.Count > 0)
        {
            handle.UseShader(_fireShader);
            var frame = (int) (age * 18);
            var opacity = fireWeight * Math.Clamp(age * 10f, 0f, 1f) * Math.Clamp((1f - cooling) * 3f, 0f, 1f);
            var tint = textures.FireColor ?? Color.White;
            foreach (var (tile, frames) in _fire)
            {
                if (!_front.IsInterior(tile))
                    continue;
                var center = (tile + Vector2Helpers.Half) * size;
                var edge = Math.Clamp((textures.Radius - Vector2.Distance(center, origin)) / 2f, 0f, 1f);
                var texture = frames[((frame + tile.GetHashCode()) & int.MaxValue) % frames.Length];
                handle.DrawTextureRect(texture, Box2.CenteredAround(center, new Vector2(size)), tint.WithAlpha(tint.A * opacity * edge));
            }
        }

        var progress = (index + 1f) / visuals.Intensity.Count;
        shader ??= _front.BeginBlast(age, cooling, progress, textures.Radius, textures.Seed, textures.FireColor);
        handle.UseShader(shader);
        _front.Draw(handle, origin, size);
    }

    protected override void DisposeBehavior()
    {
        _front.Dispose();
        base.DisposeBehavior();
    }
}
