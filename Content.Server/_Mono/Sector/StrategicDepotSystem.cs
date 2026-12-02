using System.Linq;
using Content.Server._NF.Bank;
using Content.Server.Popups;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector;
using Content.Shared._Mono.Sector.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Interaction;
using Content.Shared.Stacks;
using Robust.Server.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sector;

public sealed partial class StrategicDepotSystem : EntitySystem
{
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _protos = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedStackSystem _stacks = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private BankSystem _bank = default!;

    private Dictionary<string, StrategicTradeContributionPrototype>? _byGood;
    private TimeSpan _nextUiRefresh;

    public override void Initialize()
    {
        base.Initialize();

        Subs.BuiEvents<StrategicStockpileTerminalComponent>(StrategicStockpileUiKey.Key,
            subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnStockpileOpened);
            subs.Event<StrategicStockpileBuyMessage>(OnBuy);
            subs.Event<StrategicStockpileWithdrawMessage>(OnWithdraw);
        });

        _protos.PrototypesReloaded += _ => _byGood = null;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<StrategicOutpostComponent>();
        while (query.MoveNext(out var grid, out var outpost))
        {
            TickClaim(grid, outpost);
            TickPassiveIncome(grid, outpost);
            TickIo(grid, outpost);
        }

        var materialQuery = EntityQueryEnumerator<StrategicMaterialStorageComponent, StrategicOutpostComponent>();
        while (materialQuery.MoveNext(out var grid, out var storage, out var outpost))
        {
            TickMaterialUpkeep(grid, storage, outpost);
        }

        if (_timing.CurTime < _nextUiRefresh)
            return;

        _nextUiRefresh = _timing.CurTime + TimeSpan.FromSeconds(0.5);
        RefreshOpenStockpileUis();
    }

    private void TickIo(EntityUid grid, StrategicOutpostComponent outpost)
    {
        if (outpost.Control != SectorControl.Controlled || outpost.Owner == null)
            return;

        if (outpost.IoInterval <= 0f)
            return;

        if (outpost.IoInputs.Count == 0 && outpost.IoOutputs.Count == 0 && outpost.PoolUpkeep.Count == 0)
            return;

        if (outpost.NextIoTick <= TimeSpan.Zero)
        {
            outpost.NextIoTick = _timing.CurTime + TimeSpan.FromSeconds(outpost.IoInterval);
            Dirty(grid, outpost);
            return;
        }

        if (_timing.CurTime < outpost.NextIoTick)
            return;

        outpost.NextIoTick = _timing.CurTime + TimeSpan.FromSeconds(outpost.IoInterval);

        var changed = false;

        foreach (var (res, amount) in outpost.PoolUpkeep)
        {
            if (amount <= 0)
                continue;

            var have = outpost.Pools.GetValueOrDefault(res, 0);
            if (have <= 0)
                continue;

            outpost.Pools[res] = Math.Max(0, have - amount);
            changed = true;
        }

        var canIo = true;
        foreach (var (res, amount) in outpost.IoInputs)
        {
            if (amount <= 0)
                continue;

            if (outpost.Pools.GetValueOrDefault(res, 0) < amount)
            {
                canIo = false;
                break;
            }
        }

        if (canIo && (outpost.IoInputs.Count > 0 || outpost.IoOutputs.Count > 0))
        {
            foreach (var (res, amount) in outpost.IoInputs)
            {
                if (amount <= 0)
                    continue;

                outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) - amount;
            }

            foreach (var (res, amount) in outpost.IoOutputs)
            {
                if (amount <= 0)
                    continue;

                outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) + amount;
            }

            changed = true;
        }

        if (changed)
            Dirty(grid, outpost);
    }

    private void TickMaterialUpkeep(EntityUid grid, StrategicMaterialStorageComponent storage, StrategicOutpostComponent outpost)
    {
        if (storage.UpkeepIntervalSeconds <= 0f)
            return;

        if (storage.NextUpkeep <= TimeSpan.Zero)
        {
            storage.NextUpkeep = _timing.CurTime + TimeSpan.FromSeconds(storage.UpkeepIntervalSeconds);
            Dirty(grid, storage);
            return;
        }

        if (_timing.CurTime < storage.NextUpkeep)
            return;

        storage.NextUpkeep = _timing.CurTime + TimeSpan.FromSeconds(storage.UpkeepIntervalSeconds);

        var n = storage.Materials.Values.Sum();

        if (n <= 0)
            return;

        var cost = storage.UpkeepBaseCash
                   + storage.UpkeepLinearPerUnit * n
                   + storage.UpkeepQuadraticPerUnit * n * n;
        var cash = Math.Clamp((int)Math.Ceiling(cost), 0, storage.UpkeepCashCap);

        if (outpost.Balance < cash)
        {
            Dirty(grid, storage);
            return;
        }

        outpost.Balance -= cash;
        Dirty(grid, outpost);
        Dirty(grid, storage);
    }

    private void TickClaim(EntityUid grid, StrategicOutpostComponent outpost)
    {
        if (outpost.ClaimStart == null)
            return;

        var elapsed = (float)(_timing.CurTime - outpost.ClaimStart.Value).TotalSeconds;
        var duration = Math.Max(0.01f, outpost.ClaimDuration);

        if (outpost.Relinquishing)
        {
            outpost.ClaimProgress = 1f - Math.Clamp(elapsed / duration, 0f, 1f);
            if (outpost.ClaimProgress <= 0f)
            {
                outpost.ClaimProgress = 0f;
                outpost.ClaimStart = null;
                outpost.Relinquishing = false;
                outpost.Owner = null;
                outpost.ClaimingCompany = null;
                outpost.Control = SectorControl.Unclaimed;
            }

            Dirty(grid, outpost);
            return;
        }

        if (outpost.ClaimingCompany == null)
            return;

        outpost.ClaimProgress = Math.Clamp(elapsed / duration, 0f, 1f);
        if (outpost.ClaimProgress >= 1f)
        {
            outpost.ClaimProgress = 1f;
            outpost.ClaimStart = null;
            outpost.Owner = outpost.ClaimingCompany;
            outpost.ClaimingCompany = null;
            outpost.Control = SectorControl.Controlled;
            outpost.Relinquishing = false;
        }

        Dirty(grid, outpost);
    }

    private void TickPassiveIncome(EntityUid grid, StrategicOutpostComponent outpost)
    {
        if (outpost.PassiveIncome <= 0 || outpost.PassiveIncomeInterval <= 0f)
            return;

        if (outpost.Control != SectorControl.Controlled || outpost.Owner == null)
            return;

        if (outpost.NextPassiveIncome <= TimeSpan.Zero)
        {
            outpost.NextPassiveIncome = _timing.CurTime + TimeSpan.FromSeconds(outpost.PassiveIncomeInterval);
            Dirty(grid, outpost);
            return;
        }

        if (_timing.CurTime < outpost.NextPassiveIncome)
            return;

        outpost.Balance += outpost.PassiveIncome;
        outpost.NextPassiveIncome = _timing.CurTime + TimeSpan.FromSeconds(outpost.PassiveIncomeInterval);
        Dirty(grid, outpost);
    }

    public bool TryGetOutpostFromMachine(EntityUid machine, out EntityUid grid, out StrategicOutpostComponent outpost)
    {
        grid = default!;
        outpost = null!;

        var xform = Transform(machine);
        if (xform.GridUid is not { } g)
            return false;

        if (!TryComp(g, out StrategicOutpostComponent? op))
            return false;

        grid = g;
        outpost = op;
        return true;
    }

    public void StartClaim(EntityUid grid, StrategicOutpostComponent outpost, ProtoId<CompanyPrototype> company)
    {
        outpost.Relinquishing = false;
        outpost.ClaimingCompany = company;
        outpost.ClaimStart = _timing.CurTime;
        outpost.ClaimProgress = 0f;
        if (outpost.Owner != company)
            outpost.Control = SectorControl.Contested;
        Dirty(grid, outpost);
    }

    public void StartRelinquish(EntityUid grid, StrategicOutpostComponent outpost)
    {
        outpost.Relinquishing = true;
        outpost.ClaimingCompany = null;
        outpost.ClaimStart = _timing.CurTime;
        outpost.ClaimProgress = 1f;
        Dirty(grid, outpost);
    }

    private Dictionary<string, StrategicTradeContributionPrototype> ByGood
    {
        get
        {
            if (_byGood != null)
                return _byGood;

            _byGood = new Dictionary<string, StrategicTradeContributionPrototype>();
            foreach (var proto in _protos.EnumeratePrototypes<StrategicTradeContributionPrototype>())
            {
                if (proto.Resources.Count == 0)
                    continue;

                _byGood[proto.GoodPrototype] = proto;
            }

            return _byGood;
        }
    }

    private bool TryGetActorCompany(EntityUid actor, out ProtoId<CompanyPrototype> company)
    {
        company = default;

        if (!TryComp(actor, out CompanyComponent? comp))
            return false;

        if (comp.CompanyName == "None" || string.IsNullOrWhiteSpace(comp.CompanyName.Id))
            return false;

        company = comp.CompanyName;
        return true;
    }

    private static bool SameCompany(ProtoId<CompanyPrototype>? a, ProtoId<CompanyPrototype>? b)
    {
        if (a == null || b == null)
            return false;

        return a.Value.Id == b.Value.Id;
    }

    private void OnStockpileOpened(Entity<StrategicStockpileTerminalComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateStockpileUi(ent.Owner, args.Actor);
    }

    private void UpdateStockpileUi(EntityUid terminal, EntityUid? actor = null)
    {
        if (!TryGetOutpostFromMachine(terminal, out var grid, out var outpost))
            return;

        var isOwner = false;
        if (actor != null && TryGetActorCompany(actor.Value, out var company))
            isOwner = SameCompany(outpost.Owner, company);

        var offers = BuildShopOffers(outpost);

        _ui.SetUiState(terminal,
            StrategicStockpileUiKey.Key,
            new StrategicStockpileBoundUserInterfaceState
            {
                OutpostName = MetaData(grid).EntityName,
                Owner = outpost.Owner,
                BuyEnabled = outpost.BuyEnabled,
                SellEnabled = outpost.SellEnabled,
                Balance = outpost.Balance,
                PassiveIncome = outpost.PassiveIncome,
                PassiveInterval = outpost.PassiveIncomeInterval,
                ResourcePrices = new Dictionary<StrategicResource, int>(outpost.ResourcePrices),
                Pools = new Dictionary<StrategicResource, int>(outpost.Pools),
                Offers = offers,
                IsOwner = isOwner,
            });
    }

    private List<StrategicStockpileOfferDto> BuildShopOffers(StrategicOutpostComponent outpost)
    {
        var offers = new List<StrategicStockpileOfferDto>();

        foreach (var offerId in outpost.ShopOffers)
        {
            if (outpost.DisabledShopOffers.Contains(offerId))
                continue;

            if (!_protos.TryIndex(offerId, out StrategicShopOfferPrototype? offer))
                continue;

            var canPools = true;
            foreach (var (res, need) in offer.ResourceCost)
            {
                if (need <= 0)
                    continue;

                if (outpost.Pools.GetValueOrDefault(res, 0) < need)
                {
                    canPools = false;
                    break;
                }
            }

            var name = offer.Product.Id;
            if (_protos.TryIndex(offer.Product, out var entProto))
                name = entProto.Name;

            offers.Add(new StrategicStockpileOfferDto
            {
                OfferId = offer.ID,
                Name = name,
                Resources = new Dictionary<StrategicResource, int>(offer.ResourceCost),
                CashCost = offer.CashCost,
                CanAffordPools = canPools,
                CanAffordCash = true,
            });
        }

        return offers;
    }

    private void RefreshOpenStockpileUis()
    {
        var query = EntityQueryEnumerator<StrategicStockpileTerminalComponent, UserInterfaceComponent>();
        while (query.MoveNext(out var uid, out _, out var ui))
        {
            if (!_ui.IsUiOpen((uid, ui), StrategicStockpileUiKey.Key))
                continue;

            foreach (var actor in _ui.GetActors((uid, ui), StrategicStockpileUiKey.Key))
            {
                UpdateStockpileUi(uid, actor);
            }
        }
    }

    [SubscribeLocalEvent]
    private void OnStockpileInteractUsing(Entity<StrategicStockpileTerminalComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (!TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
            return;

        if (TryComp<StackComponent>(args.Used, out var stack) &&
            MetaData(args.Used).EntityPrototype?.ID is { } protoId &&
            (protoId == "SpaceCash" || protoId.StartsWith("SpaceCash")))
        {
            args.Handled = true;
            var amount = stack.Count;
            outpost.Balance += amount;
            Dirty(grid, outpost);
            QueueDel(args.Used);
            _popup.PopupEntity(
                Loc.GetString("strategic-stockpile-cash-deposited", ("amount", amount), ("balance", outpost.Balance)),
                ent.Owner,
                args.User);
            UpdateStockpileUi(ent.Owner, args.User);
            return;
        }

        var meta = MetaData(args.Used);
        if (meta.EntityPrototype == null)
            return;

        if (!ByGood.TryGetValue(meta.EntityPrototype.ID, out var contrib))
            return;

        args.Handled = true;

        if (!outpost.SellEnabled)
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-sell-disabled"), ent.Owner, args.User);
            return;
        }

        var payout = PriceOf(outpost, contrib.Resources);
        if (payout > outpost.Balance)
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-insufficient-funds"), ent.Owner, args.User);
            return;
        }

        outpost.Balance -= payout;
        AddPools(outpost, contrib.Resources);
        Dirty(grid, outpost);
        QueueDel(args.Used);

        if (payout > 0)
        {
            var cash = SpawnAtPosition("SpaceCash", Transform(args.User).Coordinates);
            if (TryComp<StackComponent>(cash, out var cashStack))
                _stacks.SetCount(cash, payout, cashStack);
        }

        _popup.PopupEntity(
            Loc.GetString("strategic-stockpile-deposited",
                ("resource", FormatResources(contrib.Resources)),
                ("amount", 1),
                ("paid", payout)),
            ent.Owner,
            args.User);
        UpdateStockpileUi(ent.Owner, args.User);
    }

    private void OnBuy(Entity<StrategicStockpileTerminalComponent> ent, ref StrategicStockpileBuyMessage args)
    {
        if (!TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
            return;

        if (!outpost.BuyEnabled)
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-buy-disabled"), ent.Owner, args.Actor);
            return;
        }

        if (string.IsNullOrWhiteSpace(args.OfferId))
            return;

        var offerProtoId = new ProtoId<StrategicShopOfferPrototype>(args.OfferId);

        if (!outpost.ShopOffers.Contains(offerProtoId))
            return;

        if (outpost.DisabledShopOffers.Contains(offerProtoId))
            return;

        if (!_protos.TryIndex(offerProtoId, out StrategicShopOfferPrototype? offer))
            return;

        var amount = Math.Max(1, args.Amount);

        foreach (var (res, need) in offer.ResourceCost)
        {
            if (need <= 0)
                continue;

            if (outpost.Pools.GetValueOrDefault(res, 0) < need * amount)
            {
                _popup.PopupEntity(Loc.GetString("strategic-stockpile-insufficient-stock"), ent.Owner, args.Actor);
                return;
            }
        }

        var cash = offer.CashCost * amount;
        if (cash > 0 && !TryChargeActor(args.Actor, cash))
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-cannot-afford", ("cost", cash)), ent.Owner, args.Actor);
            return;
        }

        foreach (var (res, need) in offer.ResourceCost)
        {
            if (need <= 0)
                continue;

            outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) - need * amount;
        }

        if (cash > 0)
            outpost.Balance += cash;

        Dirty(grid, outpost);

        for (var i = 0; i < amount; i++)
            SpawnAtPosition(offer.Product, Transform(args.Actor).Coordinates);

        _popup.PopupEntity(
            Loc.GetString("strategic-stockpile-bought",
                ("resource", offer.ID),
                ("amount", amount),
                ("cost", cash)),
            ent.Owner,
            args.Actor);
        UpdateStockpileUi(ent.Owner, args.Actor);
    }

    private static string FormatResources(Dictionary<StrategicResource, int> resources)
    {
        return string.Join(", ",
            resources
            .Where(kv => kv.Value > 0)
            .Select(kv => $"{kv.Value} {kv.Key}"));
    }

    private static int PriceOf(StrategicOutpostComponent outpost, Dictionary<StrategicResource, int> resources)
    {
        var total = 0;
        foreach (var (res, amount) in resources)
        {
            if (amount <= 0)
                continue;
            total += amount * outpost.ResourcePrices.GetValueOrDefault(res, 0);
        }
        return total;
    }

    private static void AddPools(StrategicOutpostComponent outpost, Dictionary<StrategicResource, int> resources)
    {
        foreach (var (res, amount) in resources)
        {
            if (amount <= 0)
                continue;
            outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) + amount;
        }
    }

    private bool TryChargeActor(EntityUid actor, int cost)
    {
        if (cost <= 0)
            return true;

        if (TryComp<HandsComponent>(actor, out var hands))
        {
            foreach (var hand in hands.Hands.Values)
            {
                if (hand.HeldEntity is not { } held)
                    continue;

                if (!TryComp<StackComponent>(held, out var stack))
                    continue;

                var proto = MetaData(held).EntityPrototype?.ID;
                if (proto == null || (proto != "SpaceCash" && !proto.StartsWith("SpaceCash")))
                    continue;

                if (stack.Count < cost)
                    continue;

                _stacks.SetCount(held, stack.Count - cost, stack);
                if (stack.Count <= 0)
                    QueueDel(held);
                return true;
            }
        }

        return _bank.TryBankWithdraw(actor, cost);
    }

    private void OnWithdraw(Entity<StrategicStockpileTerminalComponent> ent, ref StrategicStockpileWithdrawMessage args)
    {
        if (!TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
            return;

        if (!TryGetActorCompany(args.Actor, out var company) || !SameCompany(outpost.Owner, company))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-not-owner"), ent.Owner, args.Actor);
            return;
        }

        var amount = Math.Clamp(args.Amount, 0, outpost.Balance);
        if (amount <= 0)
            return;

        outpost.Balance -= amount;
        Dirty(grid, outpost);

        var cash = SpawnAtPosition("SpaceCash", Transform(args.Actor).Coordinates);
        if (TryComp<StackComponent>(cash, out var stack))
            _stacks.SetCount(cash, amount, stack);

        _popup.PopupEntity(
            Loc.GetString("strategic-stockpile-cash-withdrawn", ("amount", amount), ("balance", outpost.Balance)),
            ent.Owner,
            args.Actor);
        UpdateStockpileUi(ent.Owner, args.Actor);
    }
}
