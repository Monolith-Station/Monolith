using Content.Shared.Movement.Systems; // Mono
using Content.Shared.Standing;
using Robust.Shared.Physics.Events;
using Robust.Shared.Timing; // Mono

namespace Content.Shared.Slippery;

// Mono
public sealed partial class SlidingSystem : EntitySystem
{
    [Dependency] private MovementSpeedModifierSystem _movement = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SlidingComponent, StoodEvent>(OnStand);
        SubscribeLocalEvent<SlidingComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<SlidingComponent, RefreshFrictionModifiersEvent>(OnRefreshFriction);
        SubscribeLocalEvent<SlidingComponent, StartCollideEvent>(OnStartCollide);
        SubscribeLocalEvent<SlidingComponent, EndCollideEvent>(OnEndCollide);
    }

    /// <summary>
    ///     Remove the component when the entity stands up again.
    /// </summary>
    private void OnStand(EntityUid uid, SlidingComponent component, ref StoodEvent args)
    {
        RemComp<SlidingComponent>(uid);
    }

    public void StartSliding(EntityUid uid, EntityUid source)
    {
        var sliding = EnsureComp<SlidingComponent>(uid);
        if (sliding.CollidingEntities.Add(source))
            RefreshSliding(uid, sliding);
    }

    private void OnShutdown(Entity<SlidingComponent> ent, ref ComponentShutdown args)
    {
        if (args.LifeStage < EntityLifeStage.Terminating)
            _movement.RefreshFrictionModifiers(ent);
    }

    private void OnRefreshFriction(Entity<SlidingComponent> ent, ref RefreshFrictionModifiersEvent args)
    {
        if (ent.Comp.LifeStage > ComponentLifeStage.Running)
            return;

        args.ModifyFriction(ent.Comp.FrictionModifier);
        args.ModifyAcceleration(ent.Comp.FrictionModifier);
    }

    private void RefreshSliding(EntityUid uid, SlidingComponent component)
    {
        var friction = 0f;
        var count = 0;
        foreach (var source in component.CollidingEntities)
        {
            if (!TryComp<SlipperyComponent>(source, out var slippery) || !slippery.SlipData.SuperSlippery)
                continue;

            friction += slippery.SlipData.SlipFriction;
            count++;
        }

        if (count == 0)
        {
            RemComp<SlidingComponent>(uid);
            return;
        }

        component.FrictionModifier = friction / count;
        Dirty(uid, component);
        _movement.RefreshFrictionModifiers(uid);
    }

    private void OnStartCollide(EntityUid uid, SlidingComponent component, ref StartCollideEvent args)
    {
        if (!_timing.ApplyingState && TryComp<SlipperyComponent>(args.OtherEntity, out var slippery) &&
            slippery.SlipData.SuperSlippery && component.CollidingEntities.Add(args.OtherEntity))
            RefreshSliding(uid, component);
    }

    /// <summary>
    ///     Set friction to normal when ending collision with a SuperSlippery entity.
    /// </summary>
    private void OnEndCollide(EntityUid uid, SlidingComponent component, ref EndCollideEvent args)
    {
        if (!_timing.ApplyingState && component.CollidingEntities.Remove(args.OtherEntity))
            RefreshSliding(uid, component);
    }
}
