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
    private record struct CasinoBacking(EntityUid Grid, StrategicOutpostComponent Outpost,
        CasinoHouseComponent House, bool Separate, int Balance);

    private void OnCashUiAttempt(Entity<CashComponent> ent, ref BoundUserInterfaceMessageAttempt args)
    {
        if (args.UiKey is not StackCustomSplitUiKey && args.Message is not StackCustomSplitAmountMessage)
            return;

        var parent = Transform(ent).ParentUid;
        if (TryComp<SlotMachineComponent>(parent, out var machine) && machine.Managed &&
            _slots.TryGetSlot(parent, SlotMachineComponent.CashSlot, out var slot) && slot.Item == ent.Owner)
            args.Cancel();
    }

    private bool TryBackSpin(Entity<SlotMachineComponent> ent, SlotMachineSpinMessage request, StackComponent cash,
        long peak, out CasinoBacking? backing, out string error)
    {
        backing = null;
        error = "casino-spin-unavailable";
        var machine = ent.Comp;
        var actor = request.Actor;
        if (TerminatingOrDeleted(ent.Owner) || EntityManager.IsQueuedForDeletion(ent.Owner) || TerminatingOrDeleted(actor) ||
            EntityManager.IsQueuedForDeletion(actor) || !TryComp<ActorComponent>(actor, out var user) ||
            user.PlayerSession.AttachedEntity != actor || !CanUseCasinoMachine(ent.Owner, actor) ||
            !TryComp<ActivatableUIComponent>(ent.Owner, out var active) || active.CurrentSingleUser != actor ||
            cash.StackTypeId.Id != "Credit" || cash.Unlimited || cash.Lingering || !HasComp<CashComponent>(cash.Owner) ||
            TerminatingOrDeleted(cash.Owner) || EntityManager.IsQueuedForDeletion(cash.Owner) ||
            Transform(cash.Owner).ParentUid != ent.Owner ||
            MetaData(ent.Owner).EntityPrototype is not { } proto ||
            !proto.TryComp<SlotMachineComponent>(out var defaults, Factory) || Array.IndexOf(defaults.Bets, request.Bet) < 0 ||
            !_depot.TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost) ||
            Transform(ent).ParentUid != grid || Transform(actor).GridUid != grid || !HasComp<MapGridComponent>(grid) ||
            TerminatingOrDeleted(grid) || EntityManager.IsQueuedForDeletion(grid) || !ControlledCasino(outpost) ||
            !TryComp<PersistentPoiComponent>(grid, out var poi) || !poi.ReadyToSave || !poi.PersistGrid ||
            string.IsNullOrWhiteSpace(poi.PersistenceKey) ||
            machine.CasinoOutpost != poi.PersistenceKey || machine.CasinoCompany != outpost.Owner?.Id ||
            !TryComp<CasinoHouseComponent>(grid, out var house) || house.Company != machine.CasinoCompany)
            return false;

        if (machine.CasinoView is not { } view || view.Position != Transform(ent).Coordinates ||
            view.ControlRevision != outpost.ControlRevision || view.PolicyRevision != house.PolicyRevision ||
            house.OwnershipRevision != outpost.OwnershipRevision ||
            !_ui.TryGetUiState<SlotMachineState>(ent.Owner, Key, out var state) ||
            state.Revision != request.Revision || state.Balance != cash.Count)
        {
            machine.CasinoRevision++;
            SendSlotState(ent);
            return false;
        }

        var separate = house.Policy.Separate;
        var balance = separate ? house.Balance : outpost.Balance;
        var afterStake = checked((long) balance + request.Bet);
        if (balance < 0 || afterStake < peak || afterStake > int.MaxValue)
        {
            error = "casino-spin-funds";
            return false;
        }

        backing = new CasinoBacking(grid, outpost, house, separate, balance);
        error = string.Empty;
        return true;
    }

    private int SettleCasinoSpin(CasinoBacking account, int stake, int payout)
    {
        var balance = checked((int) ((long) account.Balance + stake - payout));
        if (account.Separate)
            account.House.Balance = balance;
        else
        {
            account.Outpost.Balance = balance;
            Dirty(account.Grid, account.Outpost);
        }

        account.House.Revision++;
        return balance;
    }
}
