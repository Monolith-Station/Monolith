using System.Numerics;
using Content.Shared._Mono.Clothing;
using Robust.Client.GameObjects;
using Robust.Client.GameStates;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Clothing;

public sealed partial class ShotSplatterSystem : EntitySystem
{
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const string Layer = "ShotSplatter";
    private const string Shader = "MonoImpactSplatter";
    private List<string> _layers = new() { Layer };
    private Dictionary<EntityUid, ShotSplatterComponent> _walls = new();
    private HashSet<EntityUid> _pending = new();
    private TimeSpan _nextUpdate;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ShotSplatterComponent, AfterAutoHandleStateEvent>(OnState);
        SubscribeLocalEvent<ShotSplatterComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<ShotSplatterComponent, ReenteredPvsEvent>(OnReentered);
    }

    private void OnReentered(Entity<ShotSplatterComponent> ent, ref ReenteredPvsEvent args)
    {
        if (ent.Comp.WallMarks.Length > 0)
            _pending.Add(ent.Owner);
    }

    private void OnState(Entity<ShotSplatterComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        _pending.Add(ent.Owner);
    }

    private void Apply(Entity<ShotSplatterComponent> ent)
    {
        if (!TryComp<SpriteComponent>(ent, out var sprite))
            return;

        var style = _prototypes.Index<ShotSplatterPrototype>("Default");
        var marks = ent.Comp.WallMarks;
        if (marks.Length == 0 && ent.Comp.Diameter == 0)
            return;

        var rotation = -Transform(ent).LocalRotation;
        if (marks.Length == 0)
        {
            var offset = ent.Comp.Direction.ToVec() * style.FloorOffsetPixels;
            var index = SetLayer((ent, sprite), style, 0, ent.Comp.Variant, ent.Comp.Diameter, ent.Comp.Tint, offset, rotation);
            _sprites.LayerSetColor((ent, sprite), index, ent.Comp.Tint);
            _sprites.LayerSetVisible((ent, sprite), index, true);
            return;
        }

        for (var i = 0; i < marks.Length; i++)
        {
            var mark = marks[i];
            var direction = mark.Face.ToVec();
            var tangent = new Vector2(-direction.Y, direction.X);
            var offset = style.WallOffsets[mark.Slot];
            SetLayer((ent, sprite), style, i, mark.Variant, mark.Diameter, mark.Tint,
                tangent * offset.Y - direction * offset.X, rotation, wall: true);
        }

        RemoveLayers((ent, sprite), marks.Length);
        _walls[ent] = ent.Comp;
        Fade(ent, ent.Comp, style);
    }

    private int SetLayer(Entity<SpriteComponent> ent, ShotSplatterPrototype style, int slot, byte variant,
        byte diameter, Color tint, Vector2 offset, Angle rotation, bool wall = false)
    {
        if (_layers.Count <= slot)
            _layers.Add(Layer + slot);

        var image = style.Sprites[variant];
        var index = _sprites.LayerMapReserve((ent.Owner, ent.Comp), _layers[slot]);
        _sprites.LayerSetRsi((ent.Owner, ent.Comp), index, image.RsiPath, image.RsiState);
        var shader = ent.Comp.LayerData[index].Shader;
        if (shader is not { Mutable: true })
        {
            shader = _prototypes.Index<ShaderPrototype>(Shader).InstanceUnique();
            ent.Comp.LayerSetShader(index, shader, Shader);
        }

        shader.SetParameter("pigment", tint);
        shader.SetParameter("diameter", (float) diameter);
        var scale = diameter / (float) EyeManager.PixelsPerMeter;
        _sprites.LayerSetScale((ent.Owner, ent.Comp), index, new Vector2(scale));
        offset = new Vector2(MathF.Round(offset.X), MathF.Round(offset.Y));
        shader.SetParameter("wallClip", wall ? new Vector3(offset, EyeManager.PixelsPerMeter / 2f) : Vector3.Zero);
        offset /= EyeManager.PixelsPerMeter;
        _sprites.LayerSetRotation((ent.Owner, ent.Comp), index, rotation);
        _sprites.LayerSetOffset((ent.Owner, ent.Comp), index, rotation.RotateVec(offset));
        return index;
    }

    private void RemoveLayers(Entity<SpriteComponent> ent, int keep)
    {
        for (var i = _layers.Count - 1; i >= keep; i--)
            _sprites.RemoveLayer((ent.Owner, ent.Comp), _layers[i], false);
    }

    private void OnShutdown(Entity<ShotSplatterComponent> ent, ref ComponentShutdown args)
    {
        _pending.Remove(ent.Owner);
        _walls.Remove(ent);
        if (TryComp<SpriteComponent>(ent, out var sprite))
            RemoveLayers((ent, sprite), 0);
    }

    public override void FrameUpdate(float frameTime)
    {
        if (_pending.Count > 0)
        {
            foreach (var uid in _pending)
            {
                if (TryComp<ShotSplatterComponent>(uid, out var mark))
                    Apply((uid, mark));
            }

            _pending.Clear();
        }

        if (_walls.Count == 0 || _timing.CurTime < _nextUpdate)
            return;

        _nextUpdate = _timing.CurTime + TimeSpan.FromMilliseconds(100);
        var style = _prototypes.Index<ShotSplatterPrototype>("Default");
        foreach (var (uid, mark) in _walls)
            Fade(uid, mark, style);
    }

    private void Fade(EntityUid uid, ShotSplatterComponent mark, ShotSplatterPrototype style)
    {
        if (!TryComp<SpriteComponent>(uid, out var sprite))
        {
            _walls.Remove(uid);
            return;
        }

        var active = mark.Runoff > _timing.CurTime && (MetaData(uid).Flags & MetaDataFlags.Detached) == 0;
        var observer = active
            ? ShotSplatterComponent.GetObserverOffset(_transform, Transform(uid), _eye.CurrentEye.Position)
            : Vector2.Zero;
        for (var i = 0; i < mark.WallMarks.Length; i++)
        {
            if (!_sprites.LayerMapTryGet((uid, sprite), _layers[i], out var layer, false))
                continue;

            var stain = mark.WallMarks[i];
            var show = stain.Expires > _timing.CurTime && stain.IsFacing(observer);
            _sprites.LayerSetVisible((uid, sprite), layer, show);
            if (!show)
                continue;

            var remaining = Math.Clamp((stain.Expires - _timing.CurTime) / style.RunoffDelay, 0, 1);
            var alpha = (byte) Math.Round(stain.Tint.AByte * remaining);
            if (sprite.LayerData[layer].Color.AByte != alpha)
                _sprites.LayerSetColor((uid, sprite), layer, stain.Tint.WithAlpha(alpha));
        }

        if (!active)
            _walls.Remove(uid);
    }
}
