using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared._Mono.SlotMachine;
using Content.Shared.Cargo.Components;
using Content.Shared.Stacks;
using Content.Shared.UserInterface;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.SlotMachine;

public sealed partial class SlotMachineSystem
{
    private record struct CasinoBacking(EntityUid Grid, EntityUid Board, int Balance, SlotReserveComponent? Reserve,
        StrategicOutpostComponent? Outpost, CasinoHouseComponent? House, bool Separate);

    private void OnCashUiAttempt(Entity<CashComponent> ent, ref BoundUserInterfaceMessageAttempt args)
    {
        if (args.UiKey is not StackCustomSplitUiKey && args.Message is not StackCustomSplitAmountMessage)
            return;

        if (IsWagerCash(ent.Owner))
            args.Cancel();
    }

    private bool IsWagerCash(EntityUid uid)
    {
        var parent = Transform(uid).ParentUid;
        return HasComp<SlotMachineComponent>(parent) &&
               _slots.TryGetSlot(parent, SlotMachineComponent.CashSlot, out var slot) && slot.Item == uid;
    }

    private static int MaxMultiplier(SlotMachineComponent machine)
    {
        var peak = Math.Max(0, machine.PairMultiplier);
        foreach (var symbol in machine.Symbols)
            peak = Math.Max(peak, symbol.Multiplier);
        return peak;
    }

    private static bool Covers(int balance, int bet, long peak)
    {
        var afterStake = (long) balance + bet;
        return balance >= 0 && bet > 0 && afterStake >= peak && afterStake <= int.MaxValue;
    }

    private byte AvailableBets(SlotMachineComponent machine, int balance, StackComponent? cash)
    {
        if (cash == null || !GenuineCash(cash.Owner, cash))
            return 0;
        var maximum = _stacks.GetMaxCount(cash);
        var multiplier = MaxMultiplier(machine);
        byte mask = 0;
        for (var i = 0; i < machine.Bets.Length; i++)
        {
            var bet = machine.Bets[i];
            var peak = (long) bet * multiplier;
            if (cash.Count >= bet && cash.Count - (long) bet + peak <= maximum && Covers(balance, bet, peak))
                mask |= (byte) (1 << i);
        }
        return mask;
    }

    private bool TryBacking(Entity<SlotMachineComponent> ent, out CasinoBacking backing)
    {
        backing = default;
        var machine = ent.Comp;
        var transform = Transform(ent);
        if (!transform.Anchored || transform.GridUid is not { } grid || transform.ParentUid != grid ||
            !Live(grid) || !HasComp<MapGridComponent>(grid) || !TryBoard(ent.Owner, out var board))
            return false;

        if (!machine.Managed)
        {
            if (!TryComp<SlotReserveComponent>(board, out var reserve))
                return false;
            backing = new CasinoBacking(grid, board, reserve.Balance, reserve, null, null, false);
            return true;
        }

        if (CompOrNull<SlotReserveComponent>(board) is { Balance: not 0 } ||
            !_depot.TryGetOutpostFromMachine(ent.Owner, out var site, out var outpost) || site != grid ||
            !ControlledCasino(outpost) || !TryComp<PersistentPoiComponent>(grid, out var poi) ||
            !poi.ReadyToSave || !poi.PersistGrid || string.IsNullOrWhiteSpace(poi.PersistenceKey) ||
            machine.CasinoOutpost != poi.PersistenceKey || machine.CasinoCompany != outpost.Owner?.Id ||
            !TryComp<CasinoHouseComponent>(grid, out var house) || house.Company != machine.CasinoCompany ||
            house.OwnershipRevision != outpost.OwnershipRevision)
            return false;

        var separate = house.Policy.Separate;
        backing = new CasinoBacking(grid, board, separate ? house.Balance : outpost.Balance, null, outpost, house, separate);
        return true;
    }

    private bool TryBackSpin(Entity<SlotMachineComponent> ent, SlotMachineSpinMessage request, StackComponent cash,
        long peak, out CasinoBacking backing, out string error)
    {
        backing = default;
        error = "casino-spin-unavailable";
        var machine = ent.Comp;
        var actor = request.Actor;
        if (!Live(ent.Owner) || !Live(actor) || !TryComp<ActorComponent>(actor, out var user) ||
            user.PlayerSession.AttachedEntity != actor || !CanUseCasinoMachine(ent.Owner, actor) ||
            !TryComp<ActivatableUIComponent>(ent.Owner, out var active) || active.CurrentSingleUser != actor ||
            !GenuineCash(cash.Owner, cash) || Transform(cash.Owner).ParentUid != ent.Owner ||
            MetaData(ent.Owner).EntityPrototype is not { } proto ||
            !proto.TryComp<SlotMachineComponent>(out var defaults, Factory) || Array.IndexOf(defaults.Bets, request.Bet) < 0 ||
            !TryBacking(ent, out backing) || Transform(actor).GridUid != backing.Grid ||
            machine.CasinoView is not { } view || view.Position != Transform(ent).Coordinates || view.Board != backing.Board ||
            !ReferenceEquals(view.Session, user.PlayerSession) || view.ControlRevision != backing.Outpost?.ControlRevision ||
            view.PolicyRevision != backing.House?.PolicyRevision ||
            !_ui.TryGetUiState<SlotMachineState>(ent.Owner, Key, out var state) ||
            state.Revision != request.Revision || state.Balance != cash.Count)
            return false;

        if (!Covers(backing.Balance, request.Bet, peak))
        {
            error = machine.Managed ? "casino-spin-funds" : "casino-reserve-low";
            return false;
        }
        return true;
    }

    private int SettleCasinoSpin(CasinoBacking account, int stake, int payout)
    {
        var balance = checked((int) ((long) account.Balance + stake - payout));
        if (account.Reserve is { } reserve)
        {
            reserve.Balance = balance;
            return balance;
        }
        if (account.Separate)
            account.House!.Balance = balance;
        else
        {
            account.Outpost!.Balance = balance;
            Dirty(account.Grid, account.Outpost);
        }
        account.House!.Revision++;
        return balance;
    }
}
