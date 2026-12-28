using System.Numerics;
using Content.Shared._Mono.Body;
using Content.Shared.Actions;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Emp;
using Content.Shared.Effects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.Popups;
using Content.Shared.Stunnable;
using Content.Shared.Throwing;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Body;

public sealed partial class MieyoAugmentSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedColorFlashEffectSystem _flash = default!;
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private StaminaSystem _stamina = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ThrowingSystem _throwing = default!;
    [Dependency] private SharedStunSystem _stun = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DermalArmorComponent, DamageModifyEvent>(OnDermalHit, after: [typeof(InventorySystem)]);
        SubscribeLocalEvent<AdaptivePlatingComponent, DamageModifyEvent>(OnPlateHit, after: [typeof(InventorySystem)]);
        SubscribeLocalEvent<AdaptivePlatingComponent, EmpPulseEvent>(OnPlateEmp);
        SubscribeLocalEvent<TraumaLockComponent, MapInitEvent>(OnLockInit);
        SubscribeLocalEvent<TraumaLockComponent, ComponentShutdown>(OnLockRemoved);
        SubscribeLocalEvent<TraumaLockComponent, LockTraumaEvent>(OnLock);
        SubscribeLocalEvent<TraumaLockedComponent, DamageModifyEvent>(OnLockedHit, after: [typeof(InventorySystem)]);
        SubscribeLocalEvent<KineticHeartComponent, MapInitEvent>(OnHeartInit);
        SubscribeLocalEvent<KineticHeartComponent, ComponentShutdown>(OnHeartRemoved);
        SubscribeLocalEvent<KineticHeartComponent, DamageChangedEvent>(OnHit);
        SubscribeLocalEvent<KineticHeartComponent, KineticPulseEvent>(OnPulse);
        SubscribeLocalEvent<KineticHeartComponent, EmpPulseEvent>(OnHeartEmp);
    }

    internal static bool Physical(ProtoId<DamageTypePrototype> type) => type.Id is "Blunt" or "Slash" or "Piercing";

    private void OnDermalHit(EntityUid uid, DermalArmorComponent comp, DamageModifyEvent ev)
    {
        ev.Damage = DamageSpecifier.ApplyModifierSet(ev.Damage,
            DamageSpecifier.PenetrateArmor(comp.Modifiers, ev.ArmorPenetration));
    }

    private void OnPlateHit(EntityUid uid, AdaptivePlatingComponent comp, DamageModifyEvent ev)
    {
        var now = _clock.CurTime;
        if (now < comp.DisabledUntil)
            return;

        ProtoId<DamageTypePrototype>? dominant = null;
        var max = FixedPoint2.Zero;
        foreach (var (type, amount) in ev.Damage.DamageDict)
        {
            if (amount > max && Physical(type))
            {
                max = amount;
                dominant = type;
            }
        }

        if (dominant is not { } hit)
            return;

        comp.Blocked = FixedPoint2.Zero;
        if (now >= comp.Expires)
            comp.Hits = 0;
        if (comp.Hits > 0 && comp.Type != hit)
        {
            comp.Hits--;
            Dirty(uid, comp);
            return;
        }

        if (comp.Hits > 0)
        {
            ev.Damage = new DamageSpecifier(ev.Damage);
            ev.Damage.DamageDict[hit] = max * Math.Max(0f, 1f - comp.Step * comp.Hits);
            comp.Blocked = max - ev.Damage.DamageDict[hit];
        }
        if (now >= comp.NextSound)
        {
            comp.NextSound = now + comp.SoundInterval;
            _audio.PlayEntity(comp.Hits == 0 ? comp.EngageSound : comp.DeflectSound, uid, uid);
            _flash.RaiseEffect(comp.Hits == 0 ? Color.LightSteelBlue : Color.Gold, [uid], Filter.Pvs(uid));
        }
        comp.Type = hit;
        comp.Hits = Math.Min(comp.Limit, comp.Hits + 1);
        comp.Expires = now + comp.Memory;
        Dirty(uid, comp);
    }

    private void OnPlateEmp(Entity<AdaptivePlatingComponent> ent, ref EmpPulseEvent args)
    {
        ent.Comp.Hits = 0;
        ent.Comp.DisabledUntil = _clock.CurTime + args.Duration;
        Dirty(ent);
        args.Affected = true;
    }

    private void OnLockInit(Entity<TraumaLockComponent> ent, ref MapInitEvent args) =>
        _actions.AddAction(ent, ref ent.Comp.ActionId, ent.Comp.Action);

    private void OnLockRemoved(Entity<TraumaLockComponent> ent, ref ComponentShutdown args)
    {
        _actions.RemoveAction(ent.Comp.ActionId);
        RemCompDeferred<TraumaLockedComponent>(ent);
    }

    private void OnLock(Entity<TraumaLockComponent> ent, ref LockTraumaEvent args)
    {
        if (args.Handled)
            return;
        args.Handled = true;
        if (HasComp<TraumaLockedComponent>(ent))
        {
            Unlock(ent, ent.Comp);
            return;
        }
        AddComp(ent.Owner, new TraumaLockedComponent
        {
            Until = _clock.CurTime + ent.Comp.Duration,
            SpeedModifier = ent.Comp.SpeedModifier,
        });
        _audio.PlayPvs(ent.Comp.EngageSound, ent.Owner);
        _flash.RaiseEffect(Color.LightCyan, [ent.Owner], Filter.Pvs(ent.Owner));
        _actions.SetUseDelay(ent.Comp.ActionId, null);
        _actions.SetToggled(ent.Comp.ActionId, true);
        _popup.PopupEntity(Loc.GetString("mmc-lock-engaged", ("user", ent.Owner)), ent);
    }

    private void Unlock(EntityUid uid, TraumaLockComponent comp)
    {
        RemCompDeferred<TraumaLockedComponent>(uid);
        _actions.SetToggled(comp.ActionId, false);
        _actions.SetUseDelay(comp.ActionId, comp.Cooldown);
        _actions.SetCooldown(comp.ActionId, comp.Cooldown);
        _audio.PlayPvs(comp.ReleaseSound, uid);
        _stamina.TakeStaminaDamage(uid, comp.StaminaCost);
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<TraumaLockedComponent, TraumaLockComponent>();
        while (query.MoveNext(out var uid, out var locked, out var comp))
        {
            if (_clock.CurTime >= locked.Until)
                Unlock(uid, comp);
        }
    }

    private void OnLockedHit(EntityUid uid, TraumaLockedComponent locked, DamageModifyEvent ev)
    {
        if (!TryComp<TraumaLockComponent>(uid, out var comp))
            return;
        var reduced = new DamageSpecifier(ev.Damage);
        foreach (var (type, amount) in ev.Damage.DamageDict)
        {
            if (amount > 0 && Physical(type))
                reduced.DamageDict[type] = amount * (1f - comp.Resistance);
        }
        ev.Damage = reduced;
    }

    private void OnHeartInit(Entity<KineticHeartComponent> ent, ref MapInitEvent args) =>
        _actions.AddAction(ent, ref ent.Comp.ActionId, ent.Comp.Action);

    private void OnHeartRemoved(Entity<KineticHeartComponent> ent, ref ComponentShutdown args) =>
        _actions.RemoveAction(ent.Comp.ActionId);

    private void OnHit(EntityUid uid, KineticHeartComponent comp, DamageChangedEvent ev)
    {
        if (ev.DamageDelta == null)
            return;
        var gain = 0f;
        foreach (var (type, amount) in ev.DamageDelta.DamageDict)
        {
            if (amount > 0 && Physical(type))
                gain += amount.Float();
        }
        if (gain <= 0)
            return;
        var charge = comp.ChargeAt(_clock.CurTime);
        comp.Charge = Math.Min(comp.Capacity, charge + gain);
        comp.LastHit = _clock.CurTime;
        Dirty(uid, comp);
        if (charge < comp.Minimum && comp.Charge >= comp.Minimum)
        {
            _audio.PlayEntity(comp.ReadySound, uid, uid);
            _popup.PopupEntity(Loc.GetString("mmc-pulse-ready"), uid, uid);
        }
    }

    private void OnHeartEmp(Entity<KineticHeartComponent> ent, ref EmpPulseEvent args)
    {
        ent.Comp.Charge = 0;
        Dirty(ent);
        _popup.PopupEntity(Loc.GetString("mmc-pulse-emp"), ent, ent);
        args.Affected = true;
    }

    private void OnPulse(Entity<KineticHeartComponent> ent, ref KineticPulseEvent args)
    {
        if (args.Handled)
            return;
        var comp = ent.Comp;
        var charge = comp.ChargeAt(_clock.CurTime);
        if (charge < comp.Minimum)
        {
            _popup.PopupEntity(Loc.GetString("mmc-pulse-low"), ent, ent);
            return;
        }
        var origin = _transform.GetMapCoordinates(ent.Owner);
        var aim = _transform.ToMapCoordinates(args.Target);
        var axis = aim.Position - origin.Position;
        if (aim.MapId != origin.MapId || axis.LengthSquared() < 0.001f)
            return;
        args.Handled = true;
        comp.Charge = 0;
        Dirty(ent);
        _audio.PlayPvs(comp.PulseSound, ent.Owner);
        axis = Vector2.Normalize(axis);
        _flash.RaiseEffect(Color.Cyan, [ent.Owner], Filter.Pvs(ent.Owner));
        var point = Transform(ent.Owner).Coordinates;
        var local = (-_transform.GetWorldRotation(point.EntityId)).RotateVec(axis);
        RaiseNetworkEvent(new KineticWaveEvent(GetNetCoordinates(point), local, comp.Range, comp.ConeCosine,
            charge / comp.Capacity), Filter.Pvs(ent.Owner));
        foreach (var target in _lookup.GetEntitiesInRange(origin, comp.Range, LookupFlags.Dynamic | LookupFlags.Sundries))
        {
            if (target == ent.Owner || Transform(target).Anchored || HasComp<TraumaLockedComponent>(target))
                continue;
            var mob = HasComp<MobStateComponent>(target);
            if (!mob && !HasComp<ItemComponent>(target))
                continue;
            var offset = _transform.GetMapCoordinates(target).Position - origin.Position;
            if (Vector2.Dot(axis, offset) < offset.Length() * comp.ConeCosine ||
                !_interaction.InRangeUnobstructed(ent.Owner, target, comp.Range))
                continue;
            var distance = comp.ThrowDistance * charge / comp.Capacity;
            _throwing.TryThrow(target, axis * (mob ? distance : distance * comp.ItemMultiplier), user: ent.Owner, pushbackRatio: 0, recoil: false);
            if (mob)
                SpawnAtPosition(comp.ImpactEffect, Transform(target).Coordinates);
            if (mob && charge >= comp.KnockdownThreshold)
                _stun.TryKnockdown(target, comp.Knockdown, true);
        }
    }
}
