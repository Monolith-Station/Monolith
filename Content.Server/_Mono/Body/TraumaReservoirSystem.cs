using Content.Shared._Mono.Body;
using Content.Shared.Actions;
using Content.Shared.Damage;
using Content.Shared.Effects;
using Content.Shared.FixedPoint;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;
using Content.Shared.Inventory;
using Content.Shared.Popups;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Body;

public sealed partial class TraumaReservoirSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedColorFlashEffectSystem _flash = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private DamageableSystem _damage = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<TraumaReservoirComponent, MapInitEvent>(OnInit);
        SubscribeLocalEvent<TraumaReservoirComponent, ComponentShutdown>(OnRemove);
        SubscribeLocalEvent<TraumaReservoirComponent, DeferTraumaEvent>(OnActivate);
        SubscribeLocalEvent<DeferredTraumaComponent, DamageModifyEvent>(OnHit, after: [typeof(InventorySystem), typeof(MieyoAugmentSystem)]);
    }

    private void OnInit(Entity<TraumaReservoirComponent> ent, ref MapInitEvent args) =>
        _actions.AddAction(ent, ref ent.Comp.ActionId, ent.Comp.Action);

    private void OnRemove(Entity<TraumaReservoirComponent> ent, ref ComponentShutdown args)
    {
        _actions.RemoveAction(ent.Comp.ActionId);
        if (TryComp<DeferredTraumaComponent>(ent, out var debt) && debt.Release > _clock.CurTime)
        {
            debt.Release = _clock.CurTime;
            debt.NextTick = debt.Release;
            debt.End = debt.Release + TimeSpan.FromSeconds(debt.Remaining);
            Dirty(ent.Owner, debt);
        }
    }

    private void OnActivate(Entity<TraumaReservoirComponent> ent, ref DeferTraumaEvent args)
    {
        if (args.Handled || HasComp<DeferredTraumaComponent>(ent))
            return;
        args.Handled = true;
        var debt = AddComp<DeferredTraumaComponent>(ent);
        EnsureComp<TraumaBypassActiveComponent>(ent);
        debt.LastIntake = _clock.CurTime;
        debt.Release = _clock.CurTime + ent.Comp.Duration;
        debt.NextTick = debt.Release;
        debt.Remaining = ent.Comp.RepaymentSeconds;
        debt.End = debt.Release + TimeSpan.FromSeconds(debt.Remaining);
        debt.Capacity = ent.Comp.Capacity;
        _audio.PlayPvs(ent.Comp.EngageSound, ent.Owner);
        _flash.RaiseEffect(Color.OrangeRed, [ent.Owner], Filter.Pvs(ent.Owner));
        _actions.SetToggled(ent.Comp.ActionId, true);
    }

    private void OnHit(EntityUid uid, DeferredTraumaComponent debt, DamageModifyEvent ev)
    {
        if (_clock.CurTime >= debt.Release || !TryComp<TraumaReservoirComponent>(uid, out var heart) ||
            !TryComp<DamageableComponent>(uid, out var body))
            return;
        var room = heart.Capacity - debt.Debt.GetTotal();
        if (room <= 0)
            return;
        var incoming = ev.Damage;
        foreach (var (type, amount) in incoming.DamageDict)
        {
            if (amount <= 0 || !MieyoAugmentSystem.Physical(type) || !body.Damage.DamageDict.ContainsKey(type))
                continue;
            var stored = FixedPoint2.Min(room, amount * heart.Fraction);
            if (stored <= 0)
                continue;
            if (ev.Damage == incoming)
                ev.Damage = new DamageSpecifier(incoming);
            ev.Damage.DamageDict[type] -= stored;
            debt.Debt.DamageDict[type] = debt.Debt.DamageDict.GetValueOrDefault(type) + stored;
            room -= stored;
        }
        if (ev.Damage != incoming)
        {
            debt.Stored = debt.Debt.GetTotal();
            debt.LastIntake = _clock.CurTime;
            Dirty(uid, debt);
        }
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<DeferredTraumaComponent>();
        while (query.MoveNext(out var uid, out var debt))
        {
            if (_clock.CurTime < debt.NextTick)
                continue;
            if (debt.NextTick == debt.Release)
            {
                RemComp<TraumaBypassActiveComponent>(uid);
                if (TryComp<TraumaReservoirComponent>(uid, out var heart))
                {
                    _actions.SetToggled(heart.ActionId, false);
                    _audio.PlayEntity(heart.ReleaseSound, uid, uid);
                }
                _popup.PopupEntity(Loc.GetString("mmc-trauma-due", ("damage", debt.Debt.GetTotal().Float())), uid, uid);
            }
            if (debt.Debt.GetTotal() <= 0)
            {
                RemCompDeferred<DeferredTraumaComponent>(uid);
                continue;
            }
            debt.NextTick += TimeSpan.FromSeconds(1);
            if (!TryComp<DamageableComponent>(uid, out var body))
                continue;
            var tick = debt.Remaining <= 1 ? debt.Debt : debt.Debt / (float) debt.Remaining;
            foreach (var (type, amount) in tick.DamageDict)
                body.Damage.DamageDict[type] = body.Damage.DamageDict.GetValueOrDefault(type) + amount;
            if (tick.AnyPositive())
                _damage.DamageChanged(uid, body, tick, interruptsDoAfters: false, canSever: false);
            debt.Debt -= tick;
            if (--debt.Remaining <= 0 || debt.Debt.GetTotal() <= 0)
            {
                _popup.PopupEntity(Loc.GetString("mmc-trauma-clear"), uid, uid);
                RemCompDeferred<DeferredTraumaComponent>(uid);
            }
        }
    }
}
