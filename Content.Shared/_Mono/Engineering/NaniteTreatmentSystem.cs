using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.FixedPoint;
using Content.Shared.Popups;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Content.Shared.Repairable;
using Content.Shared.Tools.Systems;
using Robust.Shared.GameStates;
using Robust.Shared.Network;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;

namespace Content.Shared._Mono.Engineering;

[Serializable, NetSerializable]
public enum NaniteMode : byte
{
    Direct,
    Spread,
    Coat,
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class NaniteTreatmentComponent : Component
{
    [DataField, AutoNetworkedField] public NaniteMode Mode;
    [DataField(required: true)] public float Radius;
    [DataField(required: true)] public FixedPoint2 RepairBudget;
    [DataField(required: true)] public float CoatingFuel;
    [DataField(required: true)] public FixedPoint2 CoatingBudget;
    [DataField(required: true)] public FixedPoint2 CoatingRate;
    [DataField(required: true)] public TimeSpan Lifetime;
    [DataField(required: true)] public TimeSpan QuietTime;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class NaniteCoatingComponent : Component
{
    public FixedPoint2 Remaining;
    public FixedPoint2 Rate;
    public TimeSpan Expiry;
    public TimeSpan QuietTime;
    public TimeSpan NextRepair;
}

[Serializable, NetSerializable]
public sealed partial class ApplyNanitesEvent : SimpleDoAfterEvent
{
    public NaniteMode Mode;
}

public sealed partial class NaniteTreatmentSystem : EntitySystem
{
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedToolSystem _tools = default!;
    [Dependency] private DamageableSystem _damage = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private INetManager _net = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<RepairableComponent, ApplyNanitesEvent>(OnApply);
        SubscribeLocalEvent<NaniteTreatmentComponent, ExaminedEvent>(OnExamineTool);
        if (_net.IsServer)
        {
            SubscribeLocalEvent<NaniteTreatmentComponent, DoAfterAttemptEvent<SharedToolSystem.ToolDoAfterEvent>>(OnAttempt);
            SubscribeLocalEvent<NaniteTreatmentComponent, MieyoModesEvent>(OnModes);
            SubscribeLocalEvent<NaniteTreatmentComponent, MieyoSelectedEvent>(OnSelected);
            SubscribeLocalEvent<NaniteCoatingComponent, DamageChangedEvent>(OnDamaged);
            SubscribeLocalEvent<NaniteCoatingComponent, ExaminedEvent>(OnExamineCoating);
        }
    }

    private string Label(NaniteMode mode) => Loc.GetString(mode switch
    {
        NaniteMode.Spread => "mmc-nanites-spread",
        NaniteMode.Coat => "mmc-nanites-coat",
        _ => "mmc-nanites-direct",
    });

    private void OnExamineTool(Entity<NaniteTreatmentComponent> ent, ref ExaminedEvent args)
    {
        args.PushMarkup(Loc.GetString("mmc-nanites-mode", ("mode", Label(ent.Comp.Mode))));
    }

    private void OnExamineCoating(Entity<NaniteCoatingComponent> ent, ref ExaminedEvent args)
    {
        if (args.IsInDetailsRange)
            args.PushMarkup(Loc.GetString("mmc-nanites-status", ("capacity", ent.Comp.Remaining.Float()),
                ("time", Math.Max(0, (int) Math.Ceiling((ent.Comp.Expiry - _clock.CurTime).TotalSeconds)))));
    }

    private void OnModes(Entity<NaniteTreatmentComponent> ent, ref MieyoModesEvent args)
    {
        args.Options.AddRange([MieyoMode.Direct, MieyoMode.Spread, MieyoMode.Coat]);
        args.Active = ent.Comp.Mode switch
        {
            NaniteMode.Spread => MieyoMode.Spread,
            NaniteMode.Coat => MieyoMode.Coat,
            _ => MieyoMode.Direct,
        };
    }

    private void OnSelected(Entity<NaniteTreatmentComponent> ent, ref MieyoSelectedEvent args)
    {
        ent.Comp.Mode = args.Mode switch
        {
            MieyoMode.Spread => NaniteMode.Spread,
            MieyoMode.Coat => NaniteMode.Coat,
            _ => NaniteMode.Direct,
        };
        Dirty(ent);
        _popup.PopupEntity(Loc.GetString("mmc-nanites-mode", ("mode", Label(ent.Comp.Mode))), args.User, args.User);
    }

    private bool Eligible(EntityUid uid, RepairableComponent repair) =>
        Transform(uid).Anchored && !HasComp<MobStateComponent>(uid) && HasComp<DamageableComponent>(uid) &&
        repair.Damage == null && Array.IndexOf(repair.Qualities, "Applicating") >= 0;

    public void ApplyTreatment(Entity<RepairableComponent> ent, InteractUsingEvent args, NaniteTreatmentComponent tool)
    {
        if (!Eligible(ent, ent.Comp))
            return;
        if (tool.Mode == NaniteMode.Coat && HasComp<NaniteCoatingComponent>(ent))
        {
            if (_net.IsServer)
                _popup.PopupEntity(Loc.GetString("mmc-nanites-already"), ent, args.User);
            return;
        }
        var fuel = tool.Mode == NaniteMode.Coat ? tool.CoatingFuel : ent.Comp.FuelCost;
        _tools.UseTool(args.Used, args.User, ent.Owner, ent.Comp.DoAfterDelay, "Applicating", new ApplyNanitesEvent { Mode = tool.Mode }, fuel);
    }

    private void OnAttempt(Entity<NaniteTreatmentComponent> tool, ref DoAfterAttemptEvent<SharedToolSystem.ToolDoAfterEvent> args)
    {
        var job = args.Event;
        if (args.Cancelled || job.Target is not { } target)
            return;
        if (job.WrappedEvent is RepairFinishedEvent)
        {
            if (tool.Comp.Mode != NaniteMode.Direct || !TryComp<DamageableComponent>(target, out var damage) || damage.TotalDamage <= 0)
                args.Cancel();
            return;
        }
        if (job.WrappedEvent is not ApplyNanitesEvent treatment)
            return;
        if (treatment.Mode != tool.Comp.Mode || !TryComp<RepairableComponent>(target, out var repair) || !Eligible(target, repair))
        {
            args.Cancel();
            return;
        }
        if (treatment.Mode == NaniteMode.Coat)
        {
            if (HasComp<NaniteCoatingComponent>(target))
                args.Cancel();
            return;
        }
        if (_clock.CurTime < args.DoAfter.StartTime + job.Args.Delay)
            return;
        var origin = Transform(target);
        foreach (var item in _lookup.GetEntitiesInRange<RepairableComponent>(origin.Coordinates, tool.Comp.Radius, LookupFlags.Static))
        {
            if (CanSpread(job.User, origin, item))
                return;
        }
        args.Cancel();
    }

    private void OnApply(Entity<RepairableComponent> ent, ref ApplyNanitesEvent args)
    {
        if (_net.IsClient || args.Cancelled || args.Handled || !Eligible(ent, ent.Comp) ||
            !TryComp<NaniteTreatmentComponent>(args.Used, out var tool) || args.Mode != tool.Mode)
            return;
        args.Handled = true;
        if (tool.Mode == NaniteMode.Coat)
        {
            if (HasComp<NaniteCoatingComponent>(ent))
                return;
            var coating = AddComp<NaniteCoatingComponent>(ent);
            coating.Expiry = _clock.CurTime + tool.Lifetime;
            coating.QuietTime = tool.QuietTime;
            coating.NextRepair = _clock.CurTime + tool.QuietTime;
            coating.Remaining = tool.CoatingBudget;
            coating.Rate = tool.CoatingRate;
            _popup.PopupEntity(Loc.GetString("mmc-nanites-applied"), ent, args.User);
            return;
        }
        var origin = Transform(ent);
        var targets = _lookup.GetEntitiesInRange<RepairableComponent>(origin.Coordinates, tool.Radius, LookupFlags.Static);
        var count = 0;
        foreach (var target in targets)
        {
            if (CanSpread(args.User, origin, target))
                count++;
        }
        if (count == 0)
            return;
        var share = tool.RepairBudget / count;
        foreach (var target in targets)
        {
            if (CanSpread(args.User, origin, target))
                Repair(target, share);
        }
    }

    private bool CanSpread(EntityUid user, TransformComponent origin, Entity<RepairableComponent> target) =>
        Transform(target).GridUid == origin.GridUid && Eligible(target, target.Comp) &&
        Comp<DamageableComponent>(target).TotalDamage > 0 && _interaction.InRangeUnobstructed(user, target.Owner);

    private FixedPoint2 Repair(EntityUid uid, FixedPoint2 amount)
    {
        if (!TryComp<DamageableComponent>(uid, out var damage) || damage.TotalDamage <= 0)
            return FixedPoint2.Zero;
        var change = -damage.Damage * Math.Min(1f, amount.Float() / damage.TotalDamage.Float());
        var applied = _damage.TryChangeDamage(uid, change, ignoreResistances: true, interruptsDoAfters: false, ignoreGlobalModifiers: true);
        return -(applied?.GetTotal() ?? FixedPoint2.Zero);
    }

    private void OnDamaged(EntityUid uid, NaniteCoatingComponent comp, DamageChangedEvent ev)
    {
        if (ev.DamageDelta?.AnyPositive() == true)
            comp.NextRepair = _clock.CurTime + comp.QuietTime;
    }

    public override void Update(float frameTime)
    {
        if (_net.IsClient)
            return;
        var query = EntityQueryEnumerator<NaniteCoatingComponent>();
        var now = _clock.CurTime;
        while (query.MoveNext(out var uid, out var comp))
        {
            if (now >= comp.Expiry || !Transform(uid).Anchored)
            {
                RemCompDeferred<NaniteCoatingComponent>(uid);
                continue;
            }
            if (now < comp.NextRepair)
                continue;
            comp.NextRepair = now + TimeSpan.FromSeconds(1);
            comp.Remaining -= Repair(uid, FixedPoint2.Min(comp.Remaining, comp.Rate));
            if (comp.Remaining <= 0)
                RemCompDeferred<NaniteCoatingComponent>(uid);
        }
    }
}
