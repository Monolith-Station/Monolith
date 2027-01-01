using System.Diagnostics.CodeAnalysis;
using Content.Shared.Damage;
using Content.Shared.Inventory;
using Content.Shared.Inventory.Events;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Analyzers;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Shared._Mono.Armor;

public sealed partial class ArmorResponseSystem : EntitySystem
{
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;
    [Dependency] private MobThresholdSystem _threshold = default!;
    [Dependency] private MobStateSystem _mob = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ArmorReliefComponent, ModifySlowOnDamageSpeedEvent>(OnHurtSlow);
        SubscribeLocalEvent<ArmorReliefComponent, ComponentShutdown>(OnReliefShutdown);
        SubscribeLocalEvent<ArmorReliefComponent, AfterAutoHandleStateEvent>(OnReliefState);
        if (!_net.IsServer)
            return;

        SubscribeLocalEvent<ArmorResponseComponent, GotEquippedEvent>(OnResponseEquip);
        SubscribeLocalEvent<ArmorResponseComponent, GotUnequippedEvent>(OnResponseUnequip);
        SubscribeLocalEvent<ArmorResponseWearerComponent, DamageChangedEvent>(OnResponseDamage);
        SubscribeLocalEvent<ArmorReliefComponent, MobStateChangedEvent>(OnReliefMobState);
        SubscribeLocalEvent<ArmorReliefComponent, ArmorGunFiredEvent>(OnFired);
        SubscribeLocalEvent<MeleeWeaponComponent, MeleeHitEvent>(OnSwing);
    }

    public TimeSpan ImpactDuration(EntityUid wearer, TimeSpan duration)
    {
        return TryWorn(wearer, out var gear)
            ? duration * (1f - Math.Clamp(gear.ImpactReduction, 0f, 1f))
            : duration;
    }

    public bool TryWorn(EntityUid wearer, [NotNullWhen(true)] out ArmorResponseComponent? response)
    {
        response = null;
        return _inventory.TryGetSlotEntity(wearer, "outerClothing", out var gear) && TryComp(gear, out response);
    }

    private void OnResponseEquip(Entity<ArmorResponseComponent> ent, ref GotEquippedEvent args)
    {
        if ((args.SlotFlags & SlotFlags.OUTERCLOTHING) == 0 || ent.Comp.PainRelief <= 0 && ent.Comp.WindRelief <= 0)
            return;

        var wearer = EnsureComp<ArmorResponseWearerComponent>(args.Equipee);
        wearer.Suit = ent;
    }

    private void OnResponseUnequip(Entity<ArmorResponseComponent> ent, ref GotUnequippedEvent args)
    {
        if (!TryComp<ArmorResponseWearerComponent>(args.Equipee, out var state) || state.Suit != ent.Owner)
            return;

        state.Suit = null;
        RemComp<ArmorReliefComponent>(args.Equipee);
        if (state.RearmBelow <= 0 && state.PainReady <= _timing.CurTime)
            RemComp<ArmorResponseWearerComponent>(args.Equipee);
    }

    private void OnResponseDamage(Entity<ArmorResponseWearerComponent> ent, ref DamageChangedEvent args)
    {
        var state = ent.Comp;
        var total = args.Damageable.TotalDamage;
        if (total < state.RearmBelow)
            state.RearmBelow = 0;

        if (state.Suit == null)
        {
            if (state.RearmBelow <= 0 && state.PainReady <= _timing.CurTime)
                RemComp<ArmorResponseWearerComponent>(ent);
            return;
        }

        if (!args.DamageIncreased || args.DamageDelta == null || !TryComp<ArmorResponseComponent>(state.Suit, out var gear) ||
            !_mob.IsAlive(ent) || !_threshold.TryGetThresholdForState(ent, MobState.Critical, out var crit) || total >= crit.Value)
            return;

        var now = _timing.CurTime;
        var pain = gear.PainRelief > 0 && state.PainReady <= now;
        var trigger = crit.Value * gear.TriggerFraction;
        var wind = gear.WindRelief > 0 && state.RearmBelow == 0 && total >= trigger &&
                   total - args.DamageDelta.GetTotal() < trigger &&
                   TryComp<StandingStateComponent>(ent, out var standing) && standing.Standing && !HasComp<KnockedDownComponent>(ent);
        if (!pain && !wind)
            return;

        var active = EnsureComp<ArmorReliefComponent>(ent);
        if (pain)
        {
            active.PainUntil = now + gear.PainDuration;
            state.PainReady = now + gear.PainCooldown;
        }
        if (wind)
        {
            active.WindUntil = now + gear.WindDuration;
            state.RearmBelow = crit.Value * gear.RearmFraction;
        }
        RefreshRelief((ent.Owner, active), gear);
    }

    private void OnHurtSlow(Entity<ArmorReliefComponent> ent, ref ModifySlowOnDamageSpeedEvent args)
    {
        if (args.Speed < 1f && ent.Comp.Running && _mob.IsAlive(ent))
            args.Speed += (1f - args.Speed) * ent.Comp.Relief;
    }

    private void OnReliefShutdown(Entity<ArmorReliefComponent> ent, ref ComponentShutdown args)
    {
        ent.Comp.Relief = 0f;
        if (!TerminatingOrDeleted(ent))
            _movement.RefreshMovementSpeedModifiers(ent);
    }

    private void OnReliefState(Entity<ArmorReliefComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        _movement.RefreshMovementSpeedModifiers(ent);
    }

    private void OnReliefMobState(Entity<ArmorReliefComponent> ent, ref MobStateChangedEvent args)
    {
        if (args.NewMobState != MobState.Alive)
            RemComp<ArmorReliefComponent>(ent);
    }

    private void OnSwing(Entity<MeleeWeaponComponent> ent, ref MeleeHitEvent args)
    {
        if (args.IsHit && TryComp<ArmorReliefComponent>(args.User, out var active))
            EndWind((args.User, active));
    }

    private void OnFired(Entity<ArmorReliefComponent> ent, ref ArmorGunFiredEvent args) => EndWind(ent);

    private void EndWind(Entity<ArmorReliefComponent> ent)
    {
        if (ent.Comp.WindUntil == default)
            return;

        ent.Comp.WindUntil = default;
        RefreshRelief(ent);
    }

    private void RefreshRelief(Entity<ArmorReliefComponent> ent, ArmorResponseComponent? gear = null)
    {
        if (gear == null)
            TryWorn(ent, out gear);

        var pain = gear != null && ent.Comp.PainUntil > _timing.CurTime ? gear.PainRelief : 0f;
        var wind = gear != null && ent.Comp.WindUntil > _timing.CurTime ? gear.WindRelief : 0f;
        var relief = Math.Clamp(MathF.Max(pain, wind), 0f, 1f);
        if (relief <= 0)
        {
            RemComp<ArmorReliefComponent>(ent);
            return;
        }

        if (relief == ent.Comp.Relief)
            return;

        ent.Comp.Relief = relief;
        Dirty(ent);
        _movement.RefreshMovementSpeedModifiers(ent);
    }

    public override void Update(float frameTime)
    {
        if (!_net.IsServer)
            return;

        var query = EntityQueryEnumerator<ArmorReliefComponent>();
        while (query.MoveNext(out var uid, out var active))
        {
            var now = _timing.CurTime;
            if ((active.PainUntil == default || active.PainUntil > now) &&
                (active.WindUntil == default || active.WindUntil > now))
                continue;

            if (active.PainUntil <= now)
                active.PainUntil = default;
            if (active.WindUntil <= now)
                active.WindUntil = default;
            RefreshRelief((uid, active));
        }
    }
}
