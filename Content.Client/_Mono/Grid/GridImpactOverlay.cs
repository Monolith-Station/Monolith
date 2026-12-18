using System.Numerics;
using Content.Shared._Mono.Grid;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Grid;

public sealed partial class GridImpactOverlay : Overlay
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;

    private SharedTransformSystem _transform;
    private List<ShaderInstance> _sparks = new();
    private List<ShaderInstance> _ripples = new();
    private List<Effect> _effects = new();
    private const int MaxEffects = 24;

    private record struct Effect(EntityUid Anchor, GridImpactKind Kind, Vector2 Position, float Angle, float Strength,
        TimeSpan Start, float Duration, Color Tint);

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;
    public int ActiveCount => _effects.Count;

    public GridImpactOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transform = _entities.System<SharedTransformSystem>();
    }

    public void Add(EntityUid anchor, GridImpactKind kind, Vector2 position, float angle, float strength, Color tint)
    {
        var duration = kind switch
        {
            GridImpactKind.Spall => 0.45f,
            GridImpactKind.Sparks => 1.05f,
            _ => 0.42f + 0.55f * strength,
        };
        if (_effects.Count >= MaxEffects)
            _effects.RemoveAt(0);
        _effects.Add(new Effect(anchor, kind, position, angle, strength, _timing.CurTime, duration, tint));
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        for (var i = _effects.Count - 1; i >= 0; i--)
        {
            var effect = _effects[i];
            if ((_timing.CurTime - effect.Start).TotalSeconds >= effect.Duration || !_entities.EntityExists(effect.Anchor))
                _effects.RemoveAt(i);
        }
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ActiveCount == 0)
            return;

        var handle = args.WorldHandle;
        var sparks = 0;
        var ripples = 0;
        foreach (var ev in _effects)
        {
            if (!_entities.TryGetComponent(ev.Anchor, out TransformComponent? xform) || xform.MapID != args.MapId)
                continue;

            var (origin, rotation) = _transform.GetWorldPositionRotation(xform);
            var point = origin + rotation.RotateVec(ev.Position);
            var shield = ev.Kind == GridImpactKind.Shield;
            var extent = shield ? 4f + 16f * ev.Strength : 1.4f + 2.6f * ev.Strength;
            var size = new Vector2(extent * 2f);
            if (!args.WorldAABB.Intersects(Box2.CenteredAround(point, size)))
                continue;

            var shader = shield
                ? GetShader(_ripples, ripples++, "MonoShieldRipple")
                : GetShader(_sparks, sparks++, "MonoHullSpall");
            shader.SetParameter("life", Life(ev));
            shader.SetParameter("strength", ev.Strength);
            if (shield)
                shader.SetParameter("field_color", ev.Tint);
            else
            {
                shader.SetParameter("electrical", ev.Kind == GridImpactKind.Sparks ? 1f : 0f);
                shader.SetParameter("seed", (float) (ev.Start.TotalSeconds % 100) + ev.Position.X + ev.Position.Y * 0.71f);
            }

            handle.SetTransform(Matrix3Helpers.CreateTransform(point, rotation + new Angle(ev.Angle)));
            handle.UseShader(shader);
            handle.DrawTextureRect(Texture.White, Box2.CenteredAround(Vector2.Zero, size));
        }
        handle.SetTransform(Matrix3x2.Identity);
        handle.UseShader(null);
    }

    private float Life(Effect effect)
    {
        return Math.Clamp((float) (_timing.CurTime - effect.Start).TotalSeconds / effect.Duration, 0f, 1f);
    }

    private ShaderInstance GetShader(List<ShaderInstance> pool, int index, string id)
    {
        if (index == pool.Count)
            pool.Add(_prototypes.Index<ShaderPrototype>(id).InstanceUnique());
        return pool[index];
    }

    protected override void DisposeBehavior()
    {
        foreach (var shader in _sparks)
            shader.Dispose();
        foreach (var shader in _ripples)
            shader.Dispose();
        base.DisposeBehavior();
    }
}
