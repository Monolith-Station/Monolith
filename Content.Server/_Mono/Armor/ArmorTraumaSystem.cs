using Content.Server.Body.Components;
using Content.Server.Body.Systems;
using Content.Server.Popups;
using Content.Shared._Mono.Armor;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Inventory.Events;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Tools.Components;
using Content.Shared.Tools.Systems;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Armor;

public sealed partial class ArmorTraumaSystem : EntitySystem
{
    [Dependency] private ArmorResponseSystem _armor = default!;
    [Dependency] private BloodstreamSystem _blood = default!;
    [Dependency] private MobStateSystem _mob = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private SharedToolSystem _tools = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ArmorTraumaComponent, GotEquippedEvent>(OnEquip);
        SubscribeLocalEvent<ArmorTraumaComponent, GotUnequippedEvent>(OnUnequip);
        SubscribeLocalEvent<ArmorTraumaComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<ArmorTraumaComponent, InteractUsingEvent>(OnService);
        SubscribeLocalEvent<ArmorTraumaComponent, LiningServiceEvent>(OnServiceFinished);
        SubscribeLocalEvent<ArmorTraumaWearerComponent, DamageChangedEvent>(OnDamage);
        SubscribeLocalEvent<ArmorTraumaWearerComponent, MobStateChangedEvent>(OnMobState);
    }

    private void OnEquip(Entity<ArmorTraumaComponent> ent, ref GotEquippedEvent args)
    {
        if ((args.SlotFlags & SlotFlags.OUTERCLOTHING) == 0)
            return;

        var state = EnsureComp<ArmorTraumaWearerComponent>(args.Equipee);
        state.Suit = ent;
        state.HoldUntil = default;
        state.LiningReady = _timing.CurTime + ent.Comp.Lull;
    }

    private void OnUnequip(Entity<ArmorTraumaComponent> ent, ref GotUnequippedEvent args)
    {
        if (TryComp<ArmorTraumaWearerComponent>(args.Equipee, out var state) && state.Suit == ent.Owner)
            RemComp<ArmorTraumaWearerComponent>(args.Equipee);
    }

    private void OnDamage(Entity<ArmorTraumaWearerComponent> ent, ref DamageChangedEvent args)
    {
        if (args.DamageIncreased && TryComp<ArmorTraumaComponent>(ent.Comp.Suit, out var gear) && gear.LiningReserve > 0)
            ent.Comp.LiningReady = _timing.CurTime + gear.Lull;
    }

    private void OnMobState(Entity<ArmorTraumaWearerComponent> ent, ref MobStateChangedEvent args)
    {
        if (args.NewMobState == MobState.Dead)
            ent.Comp.HoldUntil = default;

        if (args.OldMobState != MobState.Alive || args.NewMobState != MobState.Critical ||
            !TryComp<ArmorTraumaComponent>(ent.Comp.Suit, out var gear) || gear.StasisCharges <= 0 ||
            gear.StasisDuration <= TimeSpan.Zero || ent.Comp.HoldUntil > _timing.CurTime)
            return;

        gear.StasisCharges--;
        ent.Comp.HoldUntil = _timing.CurTime + gear.StasisDuration;
        _popup.PopupEntity(Loc.GetString("armor-stasis-start"), ent, ent);
    }

    public void ApplyGel(EntityUid wearer, DamageSpecifier bleed)
    {
        if (!TryComp<ArmorTraumaWearerComponent>(wearer, out var state) ||
            !TryComp<ArmorTraumaComponent>(state.Suit, out var gear) || gear.GelReduction <= 0 || gear.GelCap <= 0)
            return;

        var piercing = FixedPoint2.Max(0, bleed.DamageDict.GetValueOrDefault("Piercing"));
        var slash = FixedPoint2.Max(0, bleed.DamageDict.GetValueOrDefault("Slash"));
        var saved = FixedPoint2.Min(gear.GelCap, (piercing + slash) * MathF.Min(gear.GelReduction, 1f));
        saved = FixedPoint2.Min(saved, bleed.GetTotal());
        if (saved <= 0)
            return;

        if (piercing > 0)
            bleed.DamageDict["Piercing"] -= FixedPoint2.Min(piercing, saved);
        if (saved > piercing)
            bleed.DamageDict["Slash"] -= saved - piercing;
    }

    public bool Holding(EntityUid wearer)
    {
        return TryComp<ArmorTraumaWearerComponent>(wearer, out var state) && state.HoldUntil > _timing.CurTime &&
               HasComp<ArmorTraumaComponent>(state.Suit);
    }

    public void TickLining(Entity<BloodstreamComponent> ent)
    {
        if (ent.Comp.BleedAmount <= 0 || !TryComp<ArmorTraumaWearerComponent>(ent, out var state) ||
            state.LiningReady > _timing.CurTime || !TryComp<ArmorTraumaComponent>(state.Suit, out var gear) ||
            gear.LiningReserve <= 0 || _mob.IsDead(ent))
            return;

        var previous = ent.Comp.BleedAmount;
        var save = MathF.Min(gear.LiningReserve, gear.ReductionPerSecond * (float) ent.Comp.UpdateInterval.TotalSeconds);
        if (save > 0 && _blood.TryModifyBleedAmount(ent, -MathF.Min(previous, save), ent.Comp))
            gear.LiningSpent = MathF.Min(gear.LiningCapacity, gear.LiningSpent + (previous - ent.Comp.BleedAmount));
    }

    private void OnService(Entity<ArmorTraumaComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || ent.Comp.LiningSpent <= 0 || ent.Comp.ServiceQuality is not { } quality ||
            _inventory.InSlotWithFlags(ent.Owner, SlotFlags.OUTERCLOTHING) || !TryComp<ToolComponent>(args.Used, out var tool) ||
            !_tools.HasQuality(args.Used, quality, tool))
            return;

        args.Handled = _tools.UseTool(args.Used, args.User, ent.Owner, ent.Comp.ServiceDelay, quality,
            new LiningServiceEvent(), ent.Comp.ServiceCost, tool);
    }

    private void OnServiceFinished(Entity<ArmorTraumaComponent> ent, ref LiningServiceEvent args)
    {
        if (args.Cancelled || args.Handled || _inventory.InSlotWithFlags(ent.Owner, SlotFlags.OUTERCLOTHING))
            return;

        args.Handled = true;
        ent.Comp.LiningSpent = 0f;
        _popup.PopupEntity(Loc.GetString("armor-lining-serviced"), ent, args.User);
    }

    private void OnExamine(Entity<ArmorTraumaComponent> ent, ref ExaminedEvent args)
    {
        var gear = ent.Comp;
        if (gear.StasisDuration > TimeSpan.Zero)
            args.PushMarkup(Loc.GetString("armor-stasis-charges", ("count", gear.StasisCharges)));
        if (gear.ReductionPerSecond > 0)
            args.PushMarkup(Loc.GetString("armor-lining-reserve", ("amount", MathF.Round(gear.LiningReserve, 2))));
    }

    public void ConfigureTreatment(EntityUid item, EntityUid actor, DoAfterArgs args)
    {
        if (!TryComp<FieldTreatmentComponent>(item, out var treatment))
            return;

        args.BreakOnDamage = true;
        args.DamageThreshold = treatment.DamageThreshold;
        if (_armor.TryWorn(actor, out var gear))
            args.DamageThreshold = FixedPoint2.Max(args.DamageThreshold, gear.SteadyThreshold);
    }
}
