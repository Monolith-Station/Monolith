using Content.Server._NF.Station.Systems;
using Content.Server.Administration.Logs;
using Content.Server.Station.Components;
using Content.Server.Station.Systems;
using Content.Shared.Database;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.UI;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Control;

public sealed partial class StrategicControlSystem
{
    [Dependency] private IAdminLogManager _audit = default!;
    [Dependency] private MetaDataSystem _metadata = default!;
    [Dependency] private StationSystem _stations = default!;
    [Dependency] private StationRenameWarpsSystems _renameWarps = default!;

    private int RenameFee(StrategicOutpostComponent outpost)
    {
        var cost = _protos.Index<StrategicSecurityPrototype>(StrategicSecurityPrototype.Outpost).RenameCostPerRadius;
        var fee = (long) cost * Math.Max(1, outpost.SectorRadius);
        return fee is > 0 and <= int.MaxValue ? (int) fee : 0;
    }

    private void OnRename(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlRenameMessage args)
    {
        var actor = args.Actor;
        if (!TryRequireIdleOwner(ent.Owner, actor, out var grid, out var outpost))
        {
            _audit.Add(LogType.Action, $"{ToPrettyString(actor)} denied outpost rename at {ToPrettyString(ent.Owner)}");
            return;
        }

        var old = MetaData(grid).EntityName;
        var fee = RenameFee(outpost);
        var name = args.Name;
        string? error = null;
        if (fee <= 0 || args.Fee != fee || args.Quote == Guid.Empty || args.Quote != outpost.RenameQuote ||
            args.Owner != outpost.Owner || args.Previous != old)
            error = "strategic-control-name-stale";
        else if (StrategicControlRenameMessage.GetNameError(name, old) is { } reason)
        {
            _audit.Add(LogType.Action, $"{ToPrettyString(actor)} failed to rename {ToPrettyString(grid)}: {reason}, fee {fee}");
            return;
        }
        else if (outpost.Balance < fee)
            error = "strategic-control-insufficient";

        if (error != null)
        {
            _audit.Add(LogType.Action, $"{ToPrettyString(actor)} failed to rename {ToPrettyString(grid)}: {error}, fee {fee}");
            _popup.PopupEntity(Loc.GetString(error), ent.Owner, actor);
            UpdateUi(ent.Owner, actor);
            return;
        }

        outpost.RenameQuote = Guid.Empty;
        _metadata.SetEntityName(grid, name);
        outpost.Balance -= fee;
        Dirty(grid, outpost);
        _audit.Add(LogType.Action, LogImpact.High, $"{ToPrettyString(actor)} renamed {ToPrettyString(grid)} from {old} to {name} for {fee}, treasury now {outpost.Balance}");
        var station = _stations.GetOwningStation(grid);
        if (station is { } stationUid)
            _stations.RenameStation(stationUid, name, false);
        if (!HasComp<StationRenameWarpsComponent>(station))
            _renameWarps.SyncWarpPointsToGrid(grid);
        _popup.PopupEntity(Loc.GetString("strategic-control-renamed", ("name", name), ("fee", fee)), ent.Owner, actor);
        UpdateUi(ent.Owner, actor);
    }

    private void OnSetTrade(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlSetTradeMessage args)
    {
        if (!TryRequireOwner(ent.Owner, args.Actor, out var grid, out var outpost))
        {
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        if (args.BuyEnabled is { } buy)
            outpost.BuyEnabled = buy;
        if (args.SellEnabled is { } sell)
            outpost.SellEnabled = sell;

        foreach (var (res, price) in args.ResourcePrices)
        {
            outpost.ResourcePrices[res] = Math.Clamp(price, 0, 1000000);
        }

        Dirty(grid, outpost);
        UpdateUi(ent.Owner, args.Actor);
    }

    private void OnSetShopPrice(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlShopPriceMessage args)
    {
        var actor = args.Actor;
        if (!TryRequireIdleOwner(ent.Owner, actor, out var grid, out var outpost))
        {
            _audit.Add(LogType.Action, $"{ToPrettyString(actor)} denied shop price change at {ToPrettyString(ent.Owner)}.");
            return;
        }

        if (args.OfferId is not { Length: > 0 and <= 128 })
            return;

        var id = new ProtoId<StrategicShopOfferPrototype>(args.OfferId);
        if (!outpost.ShopOffers.Contains(id) ||
            !_protos.TryIndex(id, out var offer) || !offer.CanSetOwnerPrice)
        {
            _audit.Add(LogType.Action, $"{ToPrettyString(actor)} tried to price an unknown or fixed offer at {ToPrettyString(grid)}.");
            _popup.PopupEntity(Loc.GetString("strategic-control-shop-not-listed"), ent.Owner, actor);
            return;
        }

        var old = outpost.ShopPrices.TryGetValue(id, out var current) ? (int?) current : null;
        var price = args.OwnerPrice;
        var minimum = _depot.MinShopPrice(outpost, offer);
        if (args.OwnershipRevision != outpost.OwnershipRevision || args.ExpectedOwnerPrice != old)
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-price-stale"), ent.Owner, actor);
        else if (price is <= 0 or > StrategicShopOfferPrototype.MaxOwnerPrice)
            _popup.PopupEntity(Loc.GetString("strategic-control-shop-price-range", ("max", StrategicShopOfferPrototype.MaxOwnerPrice)), ent.Owner, actor);
        else if ((price ?? offer.CashCost) < minimum)
            _popup.PopupEntity(Loc.GetString("strategic-control-shop-price-floor", ("min", minimum)), ent.Owner, actor);
        else if (price != old)
        {
            if (price is { } value)
                outpost.ShopPrices[id] = value;
            else
                outpost.ShopPrices.Remove(id);

            _audit.Add(LogType.Action, $"{ToPrettyString(actor)} changed {id.Id} at {ToPrettyString(grid)} from {old?.ToString() ?? "default"} to {price?.ToString() ?? "default"}.");
        }

        UpdateUi(ent.Owner, actor);
    }

    private void OnSetShopOffer(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlSetShopOfferMessage args)
    {
        if (!TryRequireOwner(ent.Owner, args.Actor, out var grid, out var outpost))
        {
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        if (string.IsNullOrWhiteSpace(args.OfferId))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-shop-invalid"), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        var offerId = new ProtoId<StrategicShopOfferPrototype>(args.OfferId);
        if (!outpost.ShopOffers.Contains(offerId))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-shop-not-listed"), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        if (args.Enabled)
            outpost.DisabledShopOffers.Remove(offerId);
        else
            outpost.DisabledShopOffers.Add(offerId);

        Dirty(grid, outpost);
        UpdateUi(ent.Owner, args.Actor);
    }
}
