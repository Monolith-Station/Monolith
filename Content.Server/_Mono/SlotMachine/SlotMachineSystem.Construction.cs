using System.Diagnostics.CodeAnalysis;
using Content.Server.Construction;
using Content.Server.Construction.Components;
using Content.Shared._Mono.SlotMachine;
using Content.Shared.Construction;
using Content.Shared.Construction.Components;
using Content.Shared.Database;
using Content.Shared.Destructible;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Tools.Systems;
using Robust.Shared.Map;

namespace Content.Server._Mono.SlotMachine;

public sealed partial class SlotMachineSystem
{
    [Dependency] private SharedToolSystem _tools = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private SharedStorageSystem _storage = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;

    private Dictionary<EntityUid, (Operator Access, DoAfterId Id)> _prying = new();

    private void InitializeCabinetConstruction()
    {
        SubscribeLocalEvent<SlotMachineComponent, UnanchorAttemptEvent>(OnCabinetUnanchor);
        SubscribeLocalEvent<SlotMachineComponent, ConstructionToolUseStartedEvent>(OnCabinetPryStarted);
        SubscribeLocalEvent<SlotMachineComponent, ConstructionInteractDoAfterEvent>(OnCabinetPryComplete,
            before: [typeof(ConstructionSystem)]);
        SubscribeLocalEvent<ConstructionComponent, DestructionEventArgs>(OnBoardDestruction);
    }

    private bool ConstructionBusy(EntityUid uid)
    {
        return TryComp<ConstructionComponent>(uid, out var construction) && construction.InteractionQueue.Count != 0 ||
               _prying.TryGetValue(uid, out var pending) && _doAfter.IsRunning(pending.Id);
    }

    private void OnCabinetUnanchor(EntityUid uid, SlotMachineComponent machine, UnanchorAttemptEvent args)
    {
        if (!Funded(uid) && !CabinetInUse(uid))
            return;
        args.Cancel();
        RejectReserve(uid, args.User, "casino-reserve-empty-first");
    }

    private bool NeedsOperator(EntityUid uid, SlotMachineComponent machine, [NotNullWhen(true)] out SlotReserveComponent? reserve)
    {
        reserve = null;
        return TryBoard(uid, out var board) && TryComp(board, out reserve) && (!machine.Managed || reserve.Balance != 0);
    }

    private bool PryOperator(EntityUid uid, EntityUid actor, EntityUid tool, out Operator access)
    {
        access = default!;
        if (_hands.GetActiveItem(actor) != tool || !_tools.HasQuality(tool, "Prying"))
            return false;
        foreach (var held in _hands.EnumerateHeld(actor))
        {
            if (held != tool && OperatorAccess(uid, actor, held, out access))
                return true;
        }
        return false;
    }

    private void GuardCabinetPry(EntityUid uid, InteractUsingEvent args)
    {
        if (!_tools.HasQuality(args.Used, "Prying"))
            return;
        var machine = Comp<SlotMachineComponent>(uid);
        if (CabinetInUse(uid))
            RejectReserve(uid, args.User, "casino-reserve-busy");
        else if (!NeedsOperator(uid, machine, out var reserve))
            return;
        else if (!PryOperator(uid, args.User, args.Used, out var access))
            RejectReserve(uid, args.User, "casino-reserve-pry");
        else if (reserve.Balance == 0 || ReturnReserve((uid, machine), access, reserve, reserve.Balance, true, true))
            return;
        else
            RejectReserve(uid, args.User, "casino-reserve-room");
        args.Handled = true;
    }

    private void OnCabinetPryStarted(EntityUid uid, SlotMachineComponent machine, ConstructionToolUseStartedEvent args)
    {
        if (NeedsOperator(uid, machine, out var reserve) && PryOperator(uid, args.User, args.Tool, out var access))
        {
            access.Balance = reserve.Balance;
            _prying[uid] = (access, args.DoAfter);
        }
    }

    private void OnCabinetPryComplete(EntityUid uid, SlotMachineComponent machine, ConstructionInteractDoAfterEvent args)
    {
        var started = _prying.TryGetValue(uid, out var pending) && pending.Id == args.DoAfter.Id;
        if (started)
            _prying.Remove(uid);
        if (args.Cancelled || args.Handled)
            return;
        if (CabinetInUse(uid))
        {
            args.Handled = true;
            RejectReserve(uid, args.User, "casino-reserve-busy");
            return;
        }
        if (!NeedsOperator(uid, machine, out var reserve))
            return;
        if (!started || args.Used is not { } tool || args.User != pending.Access.Actor ||
            _hands.GetActiveItem(args.User) != tool || !_tools.HasQuality(tool, "Prying") ||
            !CurrentOperator(uid, pending.Access) || reserve.Balance != pending.Access.Balance)
        {
            args.Handled = true;
            RejectReserve(uid, args.User, "casino-reserve-pry");
            return;
        }
        var amount = reserve.Balance;
        if (amount == 0)
            return;
        if (!ReturnReserve((uid, machine), pending.Access, reserve, amount, true, false))
        {
            args.Handled = true;
            RejectReserve(uid, args.User, "casino-reserve-room");
            return;
        }
        machine.CasinoRevision++;
        _admin.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(args.User):actor} recovered the full reserve of {amount} from {ToPrettyString(uid)} during disassembly.");
        _popup.PopupEntity(Loc.GetString("casino-reserve-returned", ("amount", amount)), uid, args.User);
    }

    private bool ReturnReserve(Entity<SlotMachineComponent> ent, Operator access, SlotReserveComponent reserve,
        int amount, bool allowPack, bool checkOnly)
    {
        if (amount <= 0 || amount > reserve.Balance || !_prototypes.TryIndex(ent.Comp.Currency, out var currency) ||
            amount > _stacks.GetMaxCount(currency.Spawn.Id))
            return false;

        var uid = Spawn(currency.Spawn, MapCoordinates.Nullspace);
        var delivered = false;
        try
        {
            if (!TryComp<StackComponent>(uid, out var stack) || !GenuineCash(uid, stack) || amount > _stacks.GetMaxCount(stack))
                return false;
            var actor = access.Actor;
            var hand = _hands.CanPickupAnyHand(actor, uid);
            EntityUid? bag = null;
            if (!hand && (!allowPack || !_inventory.TryGetSlotEntity(actor, "back", out bag) || !Live(bag.Value) ||
                !HasComp<StorageComponent>(bag) || !_storage.CanInsert(bag.Value, uid, out _, ignoreStacks: true)))
                return false;
            if (checkOnly)
                return true;
            _stacks.SetCount(uid, amount, stack);
            if (stack.Count != amount || !CurrentOperator(ent.Owner, access) || reserve.Balance != access.Balance)
                return false;
            var placed = hand
                ? _hands.TryPickupAnyHand(actor, uid, animate: false) && _hands.IsHolding(actor, uid)
                : bag is { } pack && _storage.Insert(pack, uid, out _, user: actor, stackAutomatically: false) &&
                  Transform(uid).ParentUid == pack;
            if (!placed || !Live(uid) || stack.Count != amount || !CurrentOperator(ent.Owner, access) ||
                reserve.Balance != access.Balance)
                return false;
            delivered = true;
            reserve.Balance -= amount;
            return true;
        }
        finally
        {
            if (!delivered)
                Del(uid);
        }
    }

    private void OnBoardDestruction(EntityUid uid, ConstructionComponent construction, DestructionEventArgs args)
    {
        if (!_containers.TryGetContainer(uid, "board", out var container) || container.ContainedEntities.Count != 1)
            return;
        var board = container.ContainedEntities[0];
        if (TryComp<SlotReserveComponent>(board, out var reserve) && reserve.Balance > 0 && Live(board) &&
            _containers.Remove(board, container, force: true))
            _admin.Add(LogType.Action, LogImpact.Medium,
                $"Recovered a locked board with {reserve.Balance} credits from destroyed {ToPrettyString(uid)}.");
    }

    internal bool HasCabinetFunds(EntityUid grid)
    {
        var machines = AllEntityQuery<SlotMachineComponent, TransformComponent>();
        while (machines.MoveNext(out var uid, out _, out var cabinet))
        {
            if (cabinet.GridUid == grid && _slots.TryGetSlot(uid, SlotMachineComponent.CashSlot, out var slot) && slot.Item != null)
                return true;
        }

        var query = AllEntityQuery<SlotReserveComponent, TransformComponent>();
        while (query.MoveNext(out _, out var reserve, out var transform))
        {
            if (reserve.Balance > 0 && transform.GridUid == grid)
                return true;
        }
        return false;
    }
}
