/*
 * New Frontiers - This file is licensed under AGPLv3
 * Copyright (c) 2024 New Frontiers Contributors
 * See AGPLv3.txt for details.
 */
using Content.Server.Popups;
using Content.Server.Stack;
using Content.Shared._NF.Bank.BUI;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Bank.Events;
using Content.Shared.Coordinates;
using Content.Shared.Stacks;
using Content.Shared.UserInterface;
using Robust.Server.GameObjects;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Content.Server.Administration.Logs;
using Content.Shared.Database;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration; // Mono
using Robust.Shared.Player;

namespace Content.Server._NF.Bank;

public sealed partial class BankSystem
{
    [Dependency] private IConfigurationManager _cfg = default!; // Mono
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private StackSystem _stackSystem = default!;
    [Dependency] private UserInterfaceSystem _uiSystem = default!;
    [Dependency] private SharedContainerSystem _containerSystem = default!;
    [Dependency] private IAdminLogManager _adminLogger = default!;

    private sealed record AtmView(EntityUid Uid, BankATMComponent Component, Enum Key, EntityUid Actor, ICommonSession Session);
    private Dictionary<(EntityUid, EntityUid), AtmView> _atmViews = new();

    private void InitializeATM()
    {
        SubscribeLocalEvent<BankATMComponent, BankWithdrawMessage>(OnWithdraw);
        SubscribeLocalEvent<BankATMComponent, BankDepositMessage>(OnDeposit);
        SubscribeLocalEvent<BankATMComponent, BankATMStateRequest>(OnATMRequest);
        SubscribeLocalEvent<BankATMComponent, BoundUIClosedEvent>(OnATMClosed);
        SubscribeLocalEvent<BankATMComponent, EntInsertedIntoContainerMessage>(OnCashSlotChanged);
        SubscribeLocalEvent<BankATMComponent, EntRemovedFromContainerMessage>(OnCashSlotChanged);
    }

    private bool IsViewing(AtmView view)
    {
        return ReferenceEquals(_atmViews.GetValueOrDefault((view.Uid, view.Actor)), view) &&
               TryComp<BankATMComponent>(view.Uid, out var current) && current == view.Component &&
               _playerManager.TryGetSessionById(view.Session.UserId, out var session) && session == view.Session &&
               session.AttachedEntity == view.Actor && _playerManager.TryGetSessionByEntity(view.Actor, out var owner) &&
               owner == session && _uiSystem.IsUiOpen(view.Uid, view.Key, view.Actor);
    }

    private void OnATMRequest(EntityUid uid, BankATMComponent component, BankATMStateRequest args)
    {
        if (args.Actor is not { Valid: true } player || !_uiSystem.IsUiOpen(uid, args.UiKey, player) ||
            !_playerManager.TryGetSessionByEntity(player, out var session) || session.AttachedEntity != player)
            return;

        var view = new AtmView(uid, component, args.UiKey, player, session);
        _atmViews[(uid, player)] = view;
        SendATMState(view);
    }

    private void OnATMClosed(EntityUid uid, BankATMComponent component, BoundUIClosedEvent args)
    {
        if (_atmViews.TryGetValue((uid, args.Actor), out var view) && view.Key.Equals(args.UiKey))
            _atmViews.Remove((uid, args.Actor));
    }

    private void RefreshATMViews(ICommonSession session)
    {
        foreach (var view in _atmViews.Values)
        {
            if (view.Session == session && view.Actor == session.AttachedEntity)
                SendATMState(view);
        }
    }

    private void SendATMState(AtmView view)
    {
        if (!IsViewing(view))
            return;

        GetInsertedCashAmount(view.Component, out var deposit);
        var state = TryComp<BankAccountComponent>(view.Actor, out var bank)
            ? new BankATMMenuInterfaceState(bank.Balance, _coins.GetMonoCoinsBalance(view.Session.UserId) ?? 0,
                true, GetNetDeposit(view.Component, deposit))
            : new BankATMMenuInterfaceState(0, 0, false, 0);
        _uiSystem.ServerSendUiMessage(view.Uid, view.Key, state, view.Actor);
    }

    private void DenyATM(AtmView view, string reason)
    {
        if (!IsViewing(view))
            return;

        ConsolePopup(view.Actor, Loc.GetString(reason));
        PlayDenySound(view.Uid, view.Component);
        SendATMState(view);
    }

    private async void OnWithdraw(EntityUid uid, BankATMComponent component, BankWithdrawMessage args)
    {
        var player = args.Actor;
        if (!_atmViews.TryGetValue((uid, player), out var view) || !view.Key.Equals(args.UiKey) || !IsViewing(view))
            return;

        // check for a bank account
        if (!TryComp<BankAccountComponent>(player, out var bank))
        {
            DenyATM(view, "bank-atm-menu-no-bank");
            return;
        }

        // check for sufficient funds
        if (bank.Balance < args.Amount)
        {
            DenyATM(view, "bank-insufficient-funds");
            return;
        }

        // try to actually withdraw from the bank. Validation happens on the banking system but we still indicate error.
        if (args.Amount <= 0 || !await TryPurchaseAsync(player, args.Amount, () => IsViewing(view)))
        {
            DenyATM(view, "bank-atm-menu-transaction-denied");
            return;
        }

        //spawn the cash stack of whatever cash type the ATM is configured to.
        var stackPrototype = _prototypeManager.Index<StackPrototype>(component.CashType);
        _stackSystem.Spawn(args.Amount, stackPrototype, uid.ToCoordinates());
        _adminLogger.Add(LogType.ATMUsage, LogImpact.Low, $"{ToPrettyString(player):actor} withdrew {args.Amount} from {ToPrettyString(uid)}");

        if (!IsViewing(view))
            return;
        ConsolePopup(player, Loc.GetString("bank-atm-menu-withdraw-successful"));
        PlayConfirmSound(uid, component);
        SendATMState(view);
    }

    private async void OnDeposit(EntityUid uid, BankATMComponent component, BankDepositMessage args)
    {
        var player = args.Actor;
        if (!_atmViews.TryGetValue((uid, player), out var view) || !view.Key.Equals(args.UiKey) || !IsViewing(view))
            return;

        // gets the money inside a cashslot of an ATM.
        // Dynamically knows what kind of cash to look for according to BankATMComponent
        GetInsertedCashAmount(component, out var originalDeposit);

        // make sure the user actually has a bank
        if (!HasComp<BankAccountComponent>(player))
        {
            DenyATM(view, "bank-atm-menu-no-bank");
            return;
        }

        // validating the cash slot was setup correctly in the yaml
        if (component.CashSlot.ContainerSlot is not BaseContainer cashSlot)
        {
            DenyATM(view, "bank-atm-menu-no-bank");
            return;
        }

        // validate stack prototypes
        if (component.CashSlot.ContainerSlot.ContainedEntity is not { } cash ||
            !TryComp<StackComponent>(cash, out var stackComponent) || stackComponent.StackTypeId.Id == null)
        {
            DenyATM(view, "bank-atm-menu-wrong-cash");
            return;
        }

        // and then check them against the ATM's CashType
        if (_prototypeManager.Index<StackPrototype>(component.CashType) != _prototypeManager.Index<StackPrototype>(stackComponent.StackTypeId))
        {
            DenyATM(view, "bank-atm-menu-wrong-cash");
            return;
        }

        var deposit = GetNetDeposit(component, originalDeposit);

        // try to deposit the inserted cash into a player's bank acount. Validation happens on the banking system but we still indicate error.
        if (!await TryDepositAsync(player, deposit, () => IsViewing(view) &&
                component.CashSlot.ContainerSlot == cashSlot && component.CashSlot.ContainerSlot?.ContainedEntity == cash &&
                TryComp<StackComponent>(cash, out var inserted) && inserted == stackComponent &&
                !EntityManager.IsQueuedForDeletion(cash) && stackComponent.StackTypeId == component.CashType &&
                stackComponent.Count == originalDeposit && GetNetDeposit(component, originalDeposit) == deposit))
        {
            DenyATM(view, "bank-atm-menu-transaction-denied");
            return;
        }

        // yeet and delete the stack in the cash slot after success
        _containerSystem.CleanContainer(cashSlot);
        foreach (var (account, taxCoeff) in component.TaxAccounts)
        {
            if (float.IsFinite(taxCoeff) && taxCoeff > 0.0f)
                TrySectorDeposit(account, (int) Math.Floor(originalDeposit * taxCoeff), LedgerEntryType.AtmTax);
        }

        _adminLogger.Add(LogType.ATMUsage, LogImpact.Low, $"{ToPrettyString(player):actor} deposited {deposit} into {ToPrettyString(uid)}");
        if (!IsViewing(view))
            return;
        ConsolePopup(player, Loc.GetString("bank-atm-menu-deposit-successful"));
        PlayConfirmSound(uid, component);
        SendATMState(view);
    }

    private void OnCashSlotChanged(EntityUid uid, BankATMComponent component, ContainerModifiedMessage args)
    {
        if (!TryComp<ActivatableUIComponent>(uid, out var uiComp) || uiComp.Key is null)
            return;

        foreach (var actor in _uiSystem.GetActors(uid, uiComp.Key))
        {
            if (_atmViews.TryGetValue((uid, actor), out var view))
                SendATMState(view);
        }
    }

    private static int GetNetDeposit(BankATMComponent component, int gross)
    {
        if (gross <= 0)
            return gross;

        var net = gross;
        foreach (var taxCoeff in component.TaxAccounts.Values)
        {
            if (!float.IsFinite(taxCoeff) || taxCoeff <= 0.0f)
                continue;

            var tax = Math.Floor(gross * taxCoeff);
            if (tax >= net)
                return 0;
            net -= (int) tax;
        }

        return net;
    }

    private void GetInsertedCashAmount(BankATMComponent component, out int amount)
    {
        amount = 0;
        var cashEntity = component.CashSlot.ContainerSlot?.ContainedEntity;
        // Nothing inserted: amount should be 0.
        if (cashEntity is null)
            return;

        // Invalid item inserted (doubloons, FMC, telecrystals...): amount should be negative (to denote an error)
        if (!TryComp<StackComponent>(cashEntity, out var cashStack) ||
            cashStack.StackTypeId != component.CashType)
        {
            amount = -1;
            return;
        }

        // Valid amount: output the stack's value.
        amount = cashStack.Count;
    }

    private void PlayDenySound(EntityUid uid, BankATMComponent component)
    {
        _audio.PlayPvs(_audio.GetSound(component.ErrorSound), uid);
    }

    private void PlayConfirmSound(EntityUid uid, BankATMComponent component)
    {
        _audio.PlayPvs(_audio.GetSound(component.ConfirmSound), uid);
    }

    private void ConsolePopup(EntityUid actor, string text)
    {
        if (actor is { Valid: true } player)
            _popup.PopupEntity(text, player);
    }
}
