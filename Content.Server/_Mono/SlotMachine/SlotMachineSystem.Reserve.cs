using Content.Server.Construction;
using Content.Server.Stack;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.SlotMachine;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Cargo.Components;
using Content.Shared.Construction.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Database;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.PDA;
using Content.Shared.Power;
using Content.Shared.Stacks;
using Content.Shared.UserInterface;
using Content.Shared.Verbs;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.SlotMachine;

public sealed partial class SlotMachineSystem
{
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedIdCardSystem _ids = default!;
    [Dependency] private SharedContainerSystem _containers = default!;

    private const SlotMachineUiKey ReserveKey = SlotMachineUiKey.Reserve;
    private sealed record Operator(EntityUid Actor, ICommonSession Session, EntityUid Holder, EntityUid Card,
        EntityUid Board, EntityCoordinates Position, uint Revision, uint? Control)
    {
        public Guid Ticket;
        public EntityUid? Cash;
        public int Held;
        public int? Balance;
    }

    private Dictionary<EntityUid, Operator> _operators = new();
    private List<EntityUid> _expired = new();
    private TimeSpan _nextOperatorCheck;

    private void InitializeReserves()
    {
        Subs.BuiEvents<SlotMachineComponent>(ReserveKey, subs => subs.Event<SlotReserveRequest>(OnReserveRequest));
        SubscribeLocalEvent<SlotMachineComponent, BoundUIClosedEvent>(OnSlotClosed);
        SubscribeLocalEvent<SlotMachineComponent, BoundUserInterfaceMessageAttempt>(OnSlotAttempt);
        SubscribeLocalEvent<SlotMachineComponent, ActivatableUIOpenAttemptEvent>(OnPlayerOpenAttempt);
        SubscribeLocalEvent<CashComponent, GetVerbsEvent<AlternativeVerb>>(OnCashVerbs, after: [typeof(StackSystem)]);
        SubscribeLocalEvent<SlotMachineComponent, ExaminedEvent>(OnReserveExamine);
        SubscribeLocalEvent<SlotMachineComponent, InteractUsingEvent>(OnCabinetUse,
            before: [typeof(ConstructionSystem), typeof(ItemSlotsSystem)]);
        SubscribeLocalEvent<SlotMachineComponent, PowerChangedEvent>(OnReservePower);
        SubscribeLocalEvent<SlotMachineComponent, ComponentShutdown>(OnReserveShutdown);
        SubscribeLocalEvent<IdCardComponent, EntGotRemovedFromContainerMessage>(OnCardRemoved);
        SubscribeLocalEvent<PdaComponent, EntGotRemovedFromContainerMessage>(OnPdaRemoved);
        InitializeCabinetConstruction();
    }

    private bool Live(EntityUid uid) => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);

    private bool TryBoard(EntityUid cabinet, out EntityUid board)
    {
        board = default;
        if (!_containers.TryGetContainer(cabinet, "board", out var container) || container.ContainedEntities.Count != 1)
            return false;
        board = container.ContainedEntities[0];
        return Live(board) && Transform(board).ParentUid == cabinet &&
               TryComp<ComputerBoardComponent>(board, out var computer) &&
               computer.Prototype?.Id == MetaData(cabinet).EntityPrototype?.ID;
    }

    private bool Funded(EntityUid cabinet) => TryBoard(cabinet, out var board) &&
        TryComp<SlotReserveComponent>(board, out var reserve) && reserve.Balance != 0;

    private bool GenuineCash(EntityUid uid, StackComponent stack)
    {
        return Live(uid) && stack.StackTypeId.Id == "Credit" && stack.Count > 0 &&
               stack.Count <= _stacks.GetMaxCount(stack) && !stack.Unlimited && !stack.Lingering &&
               HasComp<CashComponent>(uid) && MetaData(uid).EntityPrototype is { } proto &&
               proto.TryComp<StackComponent>(out var original, Factory) && original.StackTypeId == stack.StackTypeId &&
               !original.Unlimited && !original.Lingering && proto.HasComp<CashComponent>(Factory);
    }

    private bool OperatorAccess(EntityUid uid, EntityUid actor, EntityUid holder, out Operator access)
    {
        access = default!;
        if (!Live(uid) || !Live(actor) || !Live(holder) || !TryComp<ActorComponent>(actor, out var user) ||
            user.PlayerSession.AttachedEntity != actor || !TryComp<SlotMachineComponent>(uid, out var machine) ||
            machine.Managed || machine.Currency.Id != "Credit" || !Transform(uid).Anchored ||
            Transform(uid).GridUid is not { } grid || Transform(uid).ParentUid != grid || !Live(grid) ||
            !HasComp<MapGridComponent>(grid) || Transform(actor).GridUid != grid || !CanUseCasinoMachine(uid, actor) ||
            !TryComp<ActivatableUIComponent>(uid, out var active) || active.CurrentSingleUser != null ||
            _ui.IsUiOpen(uid, Key) || HasComp<SpinningSlotMachineComponent>(uid) ||
            !_slots.TryGetSlot(uid, SlotMachineComponent.CashSlot, out var slot) || slot.Item != null ||
            !_hands.IsHolding(actor, holder) || Transform(holder).ParentUid != actor ||
            !_ids.TryGetIdCard(holder, out var card) || !Live(card.Owner) ||
            card.Owner != holder && Transform(card.Owner).ParentUid != holder || !TryBoard(uid, out var board) ||
            TryComp<SlotReserveComponent>(board, out var reserve) && reserve.Card != card.Owner)
            return false;

        access = new Operator(actor, user.PlayerSession, holder, card.Owner, board, Transform(uid).Coordinates,
            machine.CasinoRevision, CompOrNull<StrategicOutpostComponent>(grid)?.ControlRevision);
        return true;
    }

    private bool CurrentOperator(EntityUid uid, Operator access)
    {
        return OperatorAccess(uid, access.Actor, access.Holder, out var current) &&
               ReferenceEquals(current.Session, access.Session) && access.Card == current.Card &&
               access.Board == current.Board && access.Position == current.Position &&
               access.Revision == current.Revision && access.Control == current.Control;
    }

    private void OnReserveExamine(EntityUid uid, SlotMachineComponent machine, ExaminedEvent args)
    {
        if (!machine.Managed && args.IsInDetailsRange && TryBoard(uid, out var board))
            args.PushText(Loc.GetString(HasComp<SlotReserveComponent>(board) ? "casino-reserve-tap" : "casino-reserve-setup"));
    }

    private void OnCabinetUse(EntityUid uid, SlotMachineComponent machine, InteractUsingEvent args)
    {
        if (args.Handled)
            return;
        if (!_ids.TryGetIdCard(args.Used, out _))
        {
            GuardCabinetPry(uid, args);
            return;
        }

        args.Handled = true;
        if (CabinetInUse(uid))
        {
            RejectReserve(uid, args.User, "casino-reserve-busy");
            return;
        }
        if (_hands.GetActiveItem(args.User) != args.Used || !OperatorAccess(uid, args.User, args.Used, out var access))
        {
            RejectReserve(uid, args.User, "casino-reserve-denied");
            return;
        }

        machine.CasinoRevision++;
        _operators[uid] = access with { Revision = machine.CasinoRevision };
        if (!_ui.TryOpenUi(uid, ReserveKey, args.User))
        {
            _operators.Remove(uid);
            RejectReserve(uid, args.User, "casino-reserve-denied");
        }
    }

    private void OnPlayerOpenAttempt(EntityUid uid, SlotMachineComponent machine, ActivatableUIOpenAttemptEvent args)
    {
        if (_operators.ContainsKey(uid) || ConstructionBusy(uid))
            args.Cancel();
    }

    private void OnCashVerbs(EntityUid uid, CashComponent cash, GetVerbsEvent<AlternativeVerb> args)
    {
        if (IsWagerCash(uid))
            args.Verbs.RemoveWhere(static verb => verb.Category == VerbCategory.Split);
    }

    private void OnSlotAttempt(Entity<SlotMachineComponent> ent, ref BoundUserInterfaceMessageAttempt args)
    {
        if (Equals(args.UiKey, ReserveKey))
        {
            if (args.Message is not (OpenBoundInterfaceMessage or SlotReserveRequest) ||
                !_operators.TryGetValue(ent.Owner, out var view) || view.Actor != args.Actor)
                args.Cancel();
        }
        else if (args.Message is ItemSlotButtonPressedEvent && (!Equals(args.UiKey, Key) ||
                 !TryComp<ActivatableUIComponent>(ent.Owner, out var active) || active.CurrentSingleUser != args.Actor))
            args.Cancel();
    }

    private void OnSlotClosed(Entity<SlotMachineComponent> ent, ref BoundUIClosedEvent args)
    {
        if (Equals(args.UiKey, Key) && !_ui.IsUiOpen(ent.Owner, Key))
            ent.Comp.CasinoView = null;
        if (Equals(args.UiKey, ReserveKey) && _operators.TryGetValue(ent.Owner, out var access) && access.Actor == args.Actor)
            _operators.Remove(ent.Owner);
    }

    private void CloseReserve(EntityUid uid)
    {
        if (_operators.Remove(uid, out var access))
            _ui.CloseUi(uid, ReserveKey, access.Actor);
    }

    private void OnReserveShutdown(EntityUid uid, SlotMachineComponent machine, ComponentShutdown args)
    {
        _operators.Remove(uid);
        _prying.Remove(uid);
    }

    private void OnReservePower(Entity<SlotMachineComponent> ent, ref PowerChangedEvent args)
    {
        if (!args.Powered)
        {
            CloseReserve(ent.Owner);
            _prying.Remove(ent.Owner);
        }
    }

    private void OnCardRemoved(EntityUid uid, IdCardComponent card, EntGotRemovedFromContainerMessage args)
        => RevokeCard(uid);

    private void OnPdaRemoved(EntityUid uid, PdaComponent pda, EntGotRemovedFromContainerMessage args)
        => RevokeCard(uid);

    private void RevokeCard(EntityUid uid)
    {
        foreach (var (cabinet, view) in _operators)
        {
            if (view.Card == uid || view.Holder == uid)
                CloseReserve(cabinet);
        }
        foreach (var (cabinet, pending) in _prying)
        {
            if (pending.Access.Card == uid || pending.Access.Holder == uid)
                _prying.Remove(cabinet);
        }
    }

    private EntityUid? HeldCash(Operator view, out int count)
    {
        count = 0;
        EntityUid? cash = null;
        foreach (var item in _hands.EnumerateHeld(view.Actor))
        {
            if (item == view.Holder || !TryComp<StackComponent>(item, out var stack) || !GenuineCash(item, stack))
                continue;
            if (cash != null)
            {
                count = 0;
                return null;
            }
            cash = item;
            count = stack.Count;
        }
        return cash;
    }

    private void SendReserve(EntityUid uid, Operator view)
    {
        view.Ticket = Guid.NewGuid();
        view.Cash = HeldCash(view, out var held);
        view.Held = held;
        view.Balance = CompOrNull<SlotReserveComponent>(view.Board)?.Balance;
        _ui.ServerSendUiMessage(uid, ReserveKey,
            new SlotReserveView(view.Ticket, view.Balance.HasValue, view.Balance ?? 0, held), view.Actor);
    }

    private void TickOperators()
    {
        if (_operators.Count == 0 || _timing.CurTime < _nextOperatorCheck)
            return;
        _nextOperatorCheck = _timing.CurTime + TimeSpan.FromSeconds(0.5);
        _expired.Clear();
        foreach (var (uid, view) in _operators)
        {
            if (!_ui.IsUiOpen(uid, ReserveKey, view.Actor) || !CurrentOperator(uid, view))
                _expired.Add(uid);
            else if (view.Ticket != Guid.Empty && (HeldCash(view, out var held) != view.Cash || held != view.Held))
                SendReserve(uid, view);
        }
        foreach (var uid in _expired)
            CloseReserve(uid);
    }

    private void RejectReserve(EntityUid uid, EntityUid actor, string reason)
    {
        _admin.Add(LogType.Action, LogImpact.Low,
            $"Rejected reserve operation by {ToPrettyString(actor):actor} at {ToPrettyString(uid)}: {reason}");
        _popup.PopupEntity(Loc.GetString(reason), uid, actor);
    }

    private void OnReserveRequest(Entity<SlotMachineComponent> ent, ref SlotReserveRequest args)
    {
        var uid = ent.Owner;
        if (!_operators.TryGetValue(uid, out var view) || view.Actor != args.Actor)
            return;
        if (!_ui.IsUiOpen(uid, ReserveKey, args.Actor) || !CurrentOperator(uid, view) || ConstructionBusy(uid))
        {
            RejectReserve(uid, args.Actor, "casino-reserve-denied");
            CloseReserve(uid);
            return;
        }
        if (args.Action == SlotReserveAction.Refresh && view.Ticket == Guid.Empty)
        {
            SendReserve(uid, view);
            return;
        }
        if (view.Ticket == Guid.Empty || args.Ticket != view.Ticket)
        {
            RejectReserve(uid, args.Actor, "casino-reserve-stale");
            return;
        }

        view.Ticket = Guid.Empty;
        var reserve = CompOrNull<SlotReserveComponent>(view.Board);
        var before = reserve?.Balance;
        var error = "casino-reserve-transfer";
        var amount = args.Amount;
        var success = false;
        if (before != view.Balance || HeldCash(view, out var held) != view.Cash || held != view.Held)
            error = "casino-reserve-stale";
        else if (args.Action == SlotReserveAction.Register && reserve == null && amount == 0)
        {
            reserve = AddComp<SlotReserveComponent>(view.Board);
            reserve.Card = view.Card;
            success = true;
        }
        else if (reserve != null && amount > 0)
        {
            if (args.Action == SlotReserveAction.Deposit && view.Cash is { } cash && amount <= held &&
                (long) reserve.Balance + amount <= int.MaxValue && _hands.CanDrop(view.Actor, cash) &&
                Transform(cash).ParentUid == view.Actor && TryComp<StackComponent>(cash, out var stack) &&
                GenuineCash(cash, stack) && stack.Count == held)
            {
                _ui.CloseUi(cash, StackCustomSplitUiKey.Key);
                _stacks.SetCount(cash, held - amount, stack);
                reserve.Balance += amount;
                success = true;
            }
            else if (args.Action == SlotReserveAction.Withdraw && amount <= reserve.Balance)
            {
                success = ReturnReserve(ent, view, reserve, amount, false, false);
                error = "casino-reserve-hand";
            }
        }

        if (success)
        {
            ent.Comp.CasinoRevision++;
            _admin.Add(LogType.Action, LogImpact.Medium,
                $"{ToPrettyString(args.Actor):actor} completed {args.Action} at {ToPrettyString(uid)} for {amount} credits, reserve {before ?? 0} to {reserve!.Balance}.");
            view = view with { Revision = ent.Comp.CasinoRevision };
            _operators[uid] = view;
        }
        else
            RejectReserve(uid, args.Actor, error);
        SendReserve(uid, view);
    }
}
