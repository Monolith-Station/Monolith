using System.Text.Json;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared._Mono.SlotMachine;
using Content.Shared.Database;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.SlotMachine;

public sealed partial class SlotMachineSystem
{
    private TimeSpan _nextHouseCheck;

    private TimeSpan HouseInterval => _prototypes.Index<CasinoRulesPrototype>(CasinoRulesPrototype.Outpost).Interval;

    public static void ValidateCasino(CasinoHouseSnapshot? saved)
    {
        if (saved == null)
            return;

        if (saved.Balance < 0 || saved.Target < 0 || saved.HourlyIn < 0 || saved.HourlyOut < 0 ||
            !double.IsFinite(saved.RemainingSeconds) || saved.RemainingSeconds is < 0 or > int.MaxValue ||
            saved.Owner != null && string.IsNullOrWhiteSpace(saved.Owner))
            throw new JsonException("Invalid POI casino funds or automation settings.");
    }

    public void RestoreCasino(EntityUid grid, CasinoHouseSnapshot? saved)
    {
        if (saved == null)
            return;

        ValidateCasino(saved);
        if (HasComp<CasinoHouseComponent>(grid))
            throw new InvalidOperationException("Refusing to replace a live casino balance.");

        var outpost = Comp<StrategicOutpostComponent>(grid);
        var house = AddComp<CasinoHouseComponent>(grid);
        house.Company = saved.Owner;
        house.OwnershipRevision = outpost.OwnershipRevision;
        house.Balance = saved.Balance;
        house.Policy = new CasinoPolicy(saved.Separate, saved.Target, saved.HourlyIn, saved.HourlyOut);
        house.NextAutomation = _timing.CurTime + TimeSpan.FromSeconds(saved.RemainingSeconds);
        SyncCasinoOwner(grid, outpost, house);
    }

    public CasinoHouseSnapshot? CaptureCasino(EntityUid grid)
    {
        if (!TryComp<CasinoHouseComponent>(grid, out var house))
            return null;

        var outpost = Comp<StrategicOutpostComponent>(grid);
        if (outpost.Balance < 0)
            throw new JsonException("Invalid POI casino treasury.");

        SyncCasinoOwner(grid, outpost, house);
        var snapshot = new CasinoHouseSnapshot
        {
            Owner = house.Company,
            Balance = house.Balance,
            Separate = house.Policy.Separate,
            Target = house.Policy.Target,
            HourlyIn = house.Policy.HourlyIn,
            HourlyOut = house.Policy.HourlyOut,
            RemainingSeconds = Math.Max(0, (house.NextAutomation - _timing.CurTime).TotalSeconds),
        };
        ValidateCasino(snapshot);
        return snapshot;
    }

    private static bool ControlledCasino(StrategicOutpostComponent outpost)
    {
        return outpost.Owner != null && outpost.Control == SectorControl.Controlled &&
               outpost.ClaimStart == null && outpost.Capture == null && outpost.ClaimingCompany == null &&
               !outpost.Relinquishing;
    }

    private void SyncCasinoOwner(EntityUid grid, StrategicOutpostComponent outpost, CasinoHouseComponent house)
    {
        var company = outpost.Owner?.Id;
        if (house.Company == company && house.OwnershipRevision == outpost.OwnershipRevision)
            return;

        SuspendCabinets(grid);
        house.OwnershipRevision = outpost.OwnershipRevision;
        house.Company = company;
        house.Policy = new CasinoPolicy(house.Policy.Separate, 0, 0, 0);
        house.PolicyRevision++;
        house.Revision++;
        _admin.Add(LogType.Action, LogImpact.Medium,
            $"Casino automation and cabinets suspended after ownership changed at {ToPrettyString(grid)}. House retained {house.Balance} credits.");
    }

    private void SuspendCabinets(EntityUid grid)
    {
        var key = Comp<PersistentPoiComponent>(grid).PersistenceKey;
        var query = AllEntityQuery<SlotMachineComponent>();
        while (query.MoveNext(out _, out var machine))
        {
            if (machine.CasinoOutpost != key || machine.CasinoCompany == null)
                continue;

            machine.CasinoCompany = null;
            machine.CasinoRevision++;
            machine.CasinoView = null;
        }
    }

    private CasinoHouseComponent GetCasinoHouse(EntityUid grid, StrategicOutpostComponent outpost)
    {
        if (TryComp<CasinoHouseComponent>(grid, out var house))
        {
            SyncCasinoOwner(grid, outpost, house);
            return house;
        }

        SuspendCabinets(grid);
        house = AddComp<CasinoHouseComponent>(grid);
        house.Company = outpost.Owner?.Id;
        house.OwnershipRevision = outpost.OwnershipRevision;
        house.NextAutomation = _timing.CurTime + HouseInterval;
        return house;
    }

    private void TickCasinoHouses()
    {
        var now = _timing.CurTime;
        if (now < _nextHouseCheck)
            return;

        _nextHouseCheck = now + TimeSpan.FromSeconds(1);
        var consoles = EntityQueryEnumerator<CasinoConsoleComponent, ActiveUserInterfaceComponent>();
        while (consoles.MoveNext(out var uid, out var console, out _))
        {
            if (console.Operator is { } actor && !TryCasinoAccess((uid, console), actor, false, out _, out _))
                _ui.CloseUi(uid, CasinoKey, actor);
        }

        var query = EntityQueryEnumerator<CasinoHouseComponent, StrategicOutpostComponent, PersistentPoiComponent>();
        while (query.MoveNext(out var grid, out var house, out var outpost, out var poi))
        {
            if (!poi.ReadyToSave || !poi.PersistGrid || string.IsNullOrWhiteSpace(poi.PersistenceKey) ||
                TerminatingOrDeleted(grid) || EntityManager.IsQueuedForDeletion(grid))
                continue;

            SyncCasinoOwner(grid, outpost, house);
            if (now < house.NextAutomation)
                continue;

            var interval = HouseInterval;
            if (interval <= TimeSpan.Zero)
                continue;

            house.NextAutomation = now + interval;
            var policy = house.Policy;
            if (!policy.Separate || !ControlledCasino(outpost) || outpost.Balance < 0 || house.Balance < 0)
                continue;

            var gap = policy.Target - house.Balance;
            var toHouse = gap > 0;
            var amount = toHouse
                ? Math.Min(Math.Min(gap, policy.HourlyIn), outpost.Balance)
                : Math.Min(Math.Min(-gap, policy.HourlyOut), int.MaxValue - outpost.Balance);
            if (amount > 0)
                MoveCasinoFunds(grid, outpost, house, toHouse, amount, null);
        }
    }

    private bool MoveCasinoFunds(EntityUid grid, StrategicOutpostComponent outpost, CasinoHouseComponent house,
        bool toHouse, int amount, EntityUid? actor)
    {
        if (amount <= 0 || outpost.Balance < 0 || house.Balance < 0)
            return false;

        var delta = toHouse ? (long) amount : -(long) amount;
        var treasury = checked(outpost.Balance - delta);
        var balance = checked(house.Balance + delta);
        if (treasury is < 0 or > int.MaxValue || balance is < 0 or > int.MaxValue)
            return false;

        outpost.Balance = (int) treasury;
        house.Balance = (int) balance;
        house.Revision++;
        Dirty(grid, outpost);
        if (actor is { } user)
            _admin.Add(LogType.Action, LogImpact.Medium,
                $"{ToPrettyString(user):actor} changed casino house by {delta} at {ToPrettyString(grid)}. House {balance}, treasury {treasury}.");
        else
            _admin.Add(LogType.Action, LogImpact.Medium,
                $"Casino automation changed house by {delta} at {ToPrettyString(grid)}. House {balance}, treasury {treasury}.");
        return true;
    }

    private bool TryFinanceView(Entity<CasinoConsoleComponent> ent, EntityUid actor, Guid revision,
        out MapGridComponent grid, out int[] bets, out StrategicOutpostComponent outpost, out CasinoHouseComponent house)
    {
        outpost = default!;
        house = default!;
        if (!TryCasinoAccess(ent, actor, false, out grid, out bets))
        {
            DenyCasinoAccess(ent, actor);
            return false;
        }

        var console = ent.Comp;
        outpost = Comp<StrategicOutpostComponent>(console.Grid);
        if (revision != Guid.Empty && revision == console.Revision &&
            TryComp<CasinoHouseComponent>(console.Grid, out var current) && current.Company == console.Company &&
            current.OwnershipRevision == outpost.OwnershipRevision && current.Revision == console.HouseRevision &&
            console.Treasury == outpost.Balance)
        {
            house = current;
            return true;
        }

        _admin.Add(LogType.Action, LogImpact.Low,
            $"{ToPrettyString(actor):actor} submitted a stale funding request at {ToPrettyString(ent)}");
        _popup.PopupEntity(Loc.GetString("casino-funds-stale"), ent.Owner, actor);
        return false;
    }

    private void OnCasinoTransfer(Entity<CasinoConsoleComponent> ent, ref CasinoTransferMessage args)
    {
        if (!TryFinanceView(ent, args.Actor, args.Revision, out var grid, out var bets, out var outpost, out var house))
            return;

        if (!MoveCasinoFunds(ent.Comp.Grid, outpost, house, args.ToHouse, args.Amount, args.Actor))
        {
            _admin.Add(LogType.Action, LogImpact.Low,
                $"Rejected casino transfer by {ToPrettyString(args.Actor):actor} of {args.Amount}, to house: {args.ToHouse}, at {ToPrettyString(ent)}");
            _popup.PopupEntity(Loc.GetString("casino-transfer-failed"), ent.Owner, args.Actor);
            return;
        }

        SendCasinoPage(ent, args.Actor, grid, bets, ent.Comp.Page);
    }

    private void OnCasinoPolicy(Entity<CasinoConsoleComponent> ent, ref CasinoPolicyMessage args)
    {
        if (!TryFinanceView(ent, args.Actor, args.Revision, out var grid, out var bets, out _, out var house))
            return;

        var policy = args.Policy;
        if (policy.Target < 0 || policy.HourlyIn < 0 || policy.HourlyOut < 0 || policy == house.Policy)
        {
            _admin.Add(LogType.Action, LogImpact.Low,
                $"Rejected casino settings from {ToPrettyString(args.Actor):actor} at {ToPrettyString(ent)}");
            _popup.PopupEntity(Loc.GetString("casino-funds-stale"), ent.Owner, args.Actor);
            return;
        }

        house.Policy = policy;
        house.PolicyRevision++;
        house.Revision++;
        _admin.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(args.Actor):actor} configured casino at {ToPrettyString(ent.Comp.Grid)}. Separate: {policy.Separate}, target {policy.Target}, in {policy.HourlyIn}, out {policy.HourlyOut}.");
        SendCasinoPage(ent, args.Actor, grid, bets, ent.Comp.Page);
    }
}
