using Content.Server.Administration.Logs;
using Content.Server.Construction;
using Content.Server.Popups;
using Content.Server.Power.EntitySystems;
using Content.Shared._Mono.SlotMachine;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Database;
using Content.Shared.Stacks;
using Content.Shared.UserInterface;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mono.SlotMachine;

public sealed partial class SlotMachineSystem : EntitySystem
{
    [Dependency] private IAdminLogManager _admin = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedStackSystem _stacks = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;

    private const SlotMachineUiKey Key = SlotMachineUiKey.Key;

    public override void Initialize()
    {
        base.Initialize();
        InitializeCasino();
        Subs.BuiEvents<SlotMachineComponent>(Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<SlotMachineSpinMessage>(OnSpin);
        });
        SubscribeLocalEvent<SlotMachineComponent, ConstructionChangeEntityEvent>(OnConstructionChange);
        SubscribeLocalEvent<SlotMachineComponent, EntInsertedIntoContainerMessage>(OnCashChanged);
        SubscribeLocalEvent<SlotMachineComponent, EntRemovedFromContainerMessage>(OnCashChanged);
        SubscribeLocalEvent<SlotMachineComponent, ItemSlotInsertAttemptEvent>(OnInsertAttempt);
        SubscribeLocalEvent<SlotMachineComponent, ItemSlotEjectAttemptEvent>(OnEjectAttempt);
    }

    private void OnConstructionChange(EntityUid uid, SlotMachineComponent component, ConstructionChangeEntityEvent args)
    {
        if (uid == args.Old)
            _slots.TryEject(uid, SlotMachineComponent.CashSlot, null, out _);
    }

    private void OnInsertAttempt(Entity<SlotMachineComponent> ent, ref ItemSlotInsertAttemptEvent args)
    {
        if (args.Slot.ID == SlotMachineComponent.CashSlot)
            args.Cancelled |= Busy(ent, args.User);
    }

    private void OnEjectAttempt(Entity<SlotMachineComponent> ent, ref ItemSlotEjectAttemptEvent args)
    {
        if (args.Slot.ID == SlotMachineComponent.CashSlot)
            args.Cancelled |= Busy(ent, args.User);
    }

    private bool Busy(EntityUid uid, EntityUid? user)
    {
        return user != null && (HasComp<SpinningSlotMachineComponent>(uid) ||
            Comp<ActivatableUIComponent>(uid).CurrentSingleUser is { } player && player != user);
    }

    private StackComponent? GetCash(Entity<SlotMachineComponent> ent)
    {
        if (!_slots.TryGetSlot(ent, SlotMachineComponent.CashSlot, out var slot) ||
            !TryComp<StackComponent>(slot.Item, out var cash) || cash.StackTypeId != ent.Comp.Currency)
            return null;

        return cash;
    }

    private void OnOpened(Entity<SlotMachineComponent> ent, ref BoundUIOpenedEvent args)
    {
        if (ent.Comp.Managed && (!TryComp<ActivatableUIComponent>(ent.Owner, out var active) ||
            active.CurrentSingleUser != args.Actor))
        {
            _ui.CloseUi(ent.Owner, Key, args.Actor);
            return;
        }

        if (HasComp<SpinningSlotMachineComponent>(ent))
            return;

        ent.Comp.CasinoRevision++;
        SendSlotState(ent);
    }

    private void OnCashChanged(EntityUid uid, SlotMachineComponent component, ContainerModifiedMessage args)
    {
        if (args.Container.ID != SlotMachineComponent.CashSlot)
            return;

        if (component.Managed && args is EntInsertedIntoContainerMessage)
            _ui.CloseUi(args.Entity, StackCustomSplitUiKey.Key);

        component.CasinoRevision++;
        if (HasComp<SpinningSlotMachineComponent>(uid) || !_ui.IsUiOpen(uid, Key))
            return;

        SendSlotState((uid, component));
    }

    private void SendSlotState(Entity<SlotMachineComponent> ent)
    {
        var machine = ent.Comp;
        machine.CasinoView = null;
        if (machine.Managed && _depot.TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost) &&
            TryComp<CasinoHouseComponent>(grid, out var house))
        {
            SyncCasinoOwner(grid, outpost, house);
            machine.CasinoView = (Transform(ent).Coordinates, outpost.ControlRevision, house.PolicyRevision);
        }

        _ui.SetUiState(ent.Owner, Key, new SlotMachineState(GetCash(ent)?.Count ?? 0, machine.Bets, machine.CasinoRevision));
    }

    private void OnSpin(Entity<SlotMachineComponent> ent, ref SlotMachineSpinMessage args)
    {
        var machine = ent.Comp;
        var bet = args.Bet;
        if (!_ui.IsUiOpen(ent.Owner, Key, args.Actor) || Busy(ent, args.Actor) ||
            !this.IsPowered(ent, EntityManager) || !Transform(ent).Anchored ||
            machine.Symbols.Length == 0 || machine.SpinTime <= TimeSpan.Zero)
            return;

        if (args.Revision != machine.CasinoRevision || bet <= 0 || !machine.Bets.Contains(bet))
        {
            if (machine.Managed)
            {
                _admin.Add(LogType.Action, LogImpact.Low,
                    $"Rejected stale or invalid managed bet of {bet} by {ToPrettyString(args.Actor):actor} at {ToPrettyString(ent)}.");
                _popup.PopupEntity(Loc.GetString("casino-spin-unavailable"), ent.Owner, args.Actor);
            }
            return;
        }

        var cash = GetCash(ent);
        if (cash == null || cash.Count < bet)
        {
            _popup.PopupEntity(Loc.GetString("slot-machine-insufficient"), ent, args.Actor);
            return;
        }

        var maxMultiplier = machine.PairMultiplier;
        foreach (var symbol in machine.Symbols)
            maxMultiplier = Math.Max(maxMultiplier, symbol.Multiplier);

        var remaining = checked((long) cash.Count - bet);
        var peak = checked((long) bet * Math.Max(0, maxMultiplier));
        if (checked(remaining + peak) > _stacks.GetMaxCount(cash))
        {
            _popup.PopupEntity(Loc.GetString("slot-machine-overflow"), ent, args.Actor);
            return;
        }

        CasinoBacking? backing = null;
        if (machine.Managed && !TryBackSpin(ent, args, cash, peak, out backing, out var error))
        {
            _admin.Add(LogType.Action, LogImpact.Low,
                $"Rejected managed bet of {bet} by {ToPrettyString(args.Actor):actor} at {ToPrettyString(ent)}: {error}");
            _popup.PopupEntity(Loc.GetString(error), ent.Owner, args.Actor);
            return;
        }

        var left = _random.Next(machine.Symbols.Length);
        var middle = _random.Next(machine.Symbols.Length);
        var right = _random.Next(machine.Symbols.Length);
        var triple = left == middle && middle == right;
        var multiplier = triple ? machine.Symbols[middle].Multiplier :
            left == middle || middle == right ? machine.PairMultiplier : 0;
        var payout = checked((int) ((long) bet * Math.Max(0, multiplier)));
        var jackpot = triple && multiplier == maxMultiplier;

        var spin = AddComp<SpinningSlotMachineComponent>(ent);
        spin.EndsAt = _timing.CurTime + machine.SpinTime;
        spin.ResultSound = jackpot ? machine.JackpotSound : payout > 0 ? machine.WinSound : machine.LoseSound;
        machine.CasinoRevision++;
        var credits = checked((int) (remaining + payout));
        var funds = backing is { } account ? SettleCasinoSpin(account, bet, payout) : 0;
        _stacks.SetCount(cash.Owner, credits, cash);
        if (backing is { } source)
            _admin.Add(LogType.Action, LogImpact.Low,
                $"{ToPrettyString(args.Actor):actor} bet {bet} at {ToPrettyString(ent)} and received {payout} on {ToPrettyString(source.Grid)}. Separate: {source.Separate}, balance {source.Balance} to {funds}.");
        else
            _admin.Add(LogType.Action, LogImpact.Low,
                $"{ToPrettyString(args.Actor):actor} bet {bet} at {ToPrettyString(ent)} and received {payout}");

        _appearance.SetData(ent.Owner, SlotMachineVisuals.Spinning, true);
        _audio.PlayPvs(machine.SpinSound, ent.Owner);
        _ui.SetUiState(ent.Owner, Key, new SlotMachineState(credits, machine.Bets, machine.CasinoRevision)
        {
            Bet = bet,
            Payout = payout,
            Jackpot = jackpot,
            Reels = [left, middle, right],
            EndsAt = spin.EndsAt,
        });
    }

    public override void Update(float frameTime)
    {
        TickCasinoHouses();
        var query = EntityQueryEnumerator<SpinningSlotMachineComponent>();
        while (query.MoveNext(out var uid, out var spin))
        {
            if (spin.EndsAt > _timing.CurTime)
                continue;

            _appearance.SetData(uid, SlotMachineVisuals.Spinning, false);
            if (this.IsPowered(uid, EntityManager))
                _audio.PlayPvs(spin.ResultSound, uid);
            RemCompDeferred<SpinningSlotMachineComponent>(uid);
        }
    }
}
