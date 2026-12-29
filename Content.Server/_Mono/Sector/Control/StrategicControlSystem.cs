using Content.Server._Mono.Sector.Depot;
using Content.Server._NF.PublicTransit;
using Content.Server.Popups;
using Content.Shared.Database;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.UI;
using Robust.Server.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sector.Control;

public sealed partial class StrategicControlSystem : EntitySystem
{
    [Dependency] private StrategicDepotSystem _depot = default!;
    [Dependency] private PublicTransitSystem _transit = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _protos = default!;

    private TimeSpan _nextUiRefresh;

    public override void Initialize()
    {
        base.Initialize();

        InitializeMounts();
        Subs.BuiEvents<StrategicControlTerminalComponent>(StrategicControlUiKey.Key,
            subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<BoundUIClosedEvent>(OnClosed);
            subs.Event<StrategicControlInterlockMessage>(OnInterlock);
            subs.Event<StrategicControlInstallMessage>(OnInstall);
            subs.Event<StrategicMountRequest>(OnMountRequest);
            subs.Event<StrategicControlTransferMessage>(OnTransfer);
            subs.Event<StrategicControlClaimMessage>(OnClaim);
            subs.Event<StrategicControlRelinquishMessage>(OnRelinquish);
            subs.Event<StrategicControlToggleBusStopMessage>(OnToggleBusStop);
            subs.Event<StrategicControlSetTradeMessage>(OnSetTrade);
            subs.Event<StrategicControlRenameMessage>(OnRename);
            subs.Event<StrategicControlSetShopOfferMessage>(OnSetShopOffer);
            subs.Event<StrategicControlShopPriceMessage>(OnSetShopPrice);
            subs.Event<StrategicControlReplacementMessage>(OnOrderReplacement);
            subs.Event<StrategicControlAddDrydockCompanyMessage>(OnAddDrydockCompany);
            subs.Event<StrategicControlRemoveDrydockCompanyMessage>(OnRemoveDrydockCompany);
        });
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_timing.CurTime < _nextUiRefresh)
            return;

        _nextUiRefresh = _timing.CurTime + TimeSpan.FromSeconds(0.5);

        TickMountUpkeep();
        var query = EntityQueryEnumerator<StrategicControlTerminalComponent, UserInterfaceComponent>();
        while (query.MoveNext(out var uid, out _, out var ui))
        {
            if (!_ui.IsUiOpen((uid, ui), StrategicControlUiKey.Key))
                continue;

            foreach (var actor in _ui.GetActors((uid, ui), StrategicControlUiKey.Key))
            {
                UpdateUi(uid, actor);
            }
        }
    }

    private void OnOpened(Entity<StrategicControlTerminalComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateUi(ent.Owner, args.Actor);
    }

    private void OnClosed(Entity<StrategicControlTerminalComponent> ent, ref BoundUIClosedEvent args)
    {
        _mountViews.Remove((ent.Owner, args.Actor));
        if (_depot.TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost) &&
            outpost.Capture is { } capture && capture.Terminal == ent.Owner && capture.Operator == args.Actor)
            _depot.CancelClaim(grid, outpost);
    }

    private void OnInterlock(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlInterlockMessage args)
    {
        if (!_depot.TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
            return;

        if (_depot.TrySolveInterlock(grid, outpost, ent.Owner, args))
            UpdateUi(ent.Owner, args.Actor);
    }

    private void OnInstall(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlInstallMessage args)
    {
        if (!TryRequireIdleOwner(ent.Owner, args.Actor, out var grid, out var outpost))
            return;

        var security = _protos.Index<StrategicSecurityPrototype>(StrategicSecurityPrototype.Outpost);
        if (outpost.Defenses.Count != args.ExpectedCount || !security.CanInstall(outpost.Defenses, args.Kind))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-rack-changed"), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        var cost = security.Defenses[args.Kind].Cost;
        if (outpost.Balance < cost)
            _popup.PopupEntity(Loc.GetString("strategic-control-insufficient"), ent.Owner, args.Actor);
        else
        {
            outpost.Balance -= cost;
            outpost.Defenses.Add(args.Kind);
            Dirty(grid, outpost);
            Log.Info($"{ToPrettyString(args.Actor)} installed {args.Kind} at {ToPrettyString(grid)} for {cost} from its treasury.");
        }
        UpdateUi(ent.Owner, args.Actor);
    }

    private StrategicBusStop? GetBusStop(EntityUid grid, StrategicOutpostComponent outpost) =>
        _transit.TryGetBusStop(grid, out var enabled)
            ? new StrategicBusStop(GetNetEntity(grid), outpost.ControlRevision, enabled)
            : null;

    private void OnToggleBusStop(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlToggleBusStopMessage args)
    {
        if (!TryRequireIdleOwner(ent.Owner, args.Actor, out var grid, out var outpost))
        {
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        if (args.Expected != GetBusStop(grid, outpost))
            _popup.PopupEntity(Loc.GetString("strategic-control-bus-stop-stale"), ent.Owner, args.Actor);
        else
        {
            var enabled = !args.Expected.Enabled;
            _transit.SetBusStopOverride(grid, enabled);
            _audit.Add(LogType.Action, $"{ToPrettyString(args.Actor)} set the bus stop at {ToPrettyString(grid)} to {enabled}.");
        }
        UpdateUi(ent.Owner, args.Actor);
    }

    private void UpdateUi(EntityUid terminal, EntityUid actor)
    {
        if (!_depot.TryGetOutpostFromMachine(terminal, out var grid, out var outpost))
            return;

        var worldPos = _transform.GetWorldPosition(Transform(grid));
        var hasCompany = _depot.TryGetActorCompany(actor, out var company);
        var isOwner = hasCompany && outpost.Owner == company;
        var config = Comp<StrategicControlTerminalComponent>(terminal);
        var capture = outpost.Capture;
        var session = capture != null && capture.Operator == actor && capture.Terminal == terminal ? capture : null;
        var duration = capture?.Duration ?? config.CaptureDuration(outpost);

        var idleOwner = isOwner && outpost.Control == SectorControl.Controlled && outpost.ClaimStart == null;
        var shop = new List<StrategicControlShopOfferDto>();
        foreach (var offerId in outpost.ShopOffers)
        {
            if (!_protos.TryIndex(offerId, out var offer) || !_protos.TryIndex(offer.Product, out var entProto))
                continue;

            shop.Add(new StrategicControlShopOfferDto
            {
                OfferId = offer.ID,
                Name = entProto.Name,
                Resources = new Dictionary<StrategicResource, int>(offer.ResourceCost),
                CashCost = _depot.GetShopPrice(outpost, offer),
                MinOwnerPrice = idleOwner && offer.CanSetOwnerPrice ? _depot.MinShopPrice(outpost, offer) : null,
                OwnerPrice = idleOwner && outpost.ShopPrices.TryGetValue(offerId, out var price) ? price : null,
                Enabled = !outpost.DisabledShopOffers.Contains(offerId),
            });
        }

        var fee = idleOwner ? RenameFee(outpost) : 0;
        if (fee > 0 && outpost.RenameQuote == Guid.Empty)
            outpost.RenameQuote = Guid.NewGuid();

        var challenge = session is { ChallengeSent: false } ? session.Challenge : null;

        _ui.ServerSendUiMessage(terminal, StrategicControlUiKey.Key, new StrategicControlUpdateMessage
        {
            OutpostName = MetaData(grid).EntityName,
            RenameFee = fee,
            RenameQuote = fee > 0 ? outpost.RenameQuote : Guid.Empty,
            Claimant = outpost.ClaimingCompany,
            Owner = outpost.Owner,
            Control = outpost.Control,
            ClaimProgress = outpost.ClaimProgress,
            Relinquishing = outpost.Relinquishing,
            CanClaim = hasCompany && !isOwner && outpost.ClaimStart == null,
            IsOperator = session != null,
            CaptureSeconds = (int)Math.Ceiling(duration.TotalSeconds * (capture == null ? 1 : 1 - outpost.ClaimProgress)),
            Defenses = outpost.Owner == null ? [] : outpost.Defenses.ToArray(),
            BankBalance = isOwner && outpost.ClaimStart == null ? outpost.Balance : 0,
            Cleared = capture?.Cleared ?? 0,
            Challenge = challenge,
            InterlockSeconds = session?.Challenge != null
                ? Math.Max(0, (int)Math.Ceiling((session.Deadline - _timing.CurTime).TotalSeconds)) : 0,
            BusStop = idleOwner ? GetBusStop(grid, outpost) : null,
            BuyEnabled = outpost.BuyEnabled,
            SellEnabled = outpost.SellEnabled,
            ResourcePrices = new Dictionary<StrategicResource, int>(outpost.ResourcePrices),
            Pools = new Dictionary<StrategicResource, int>(outpost.Pools),
            WorldPos = worldPos,
            ShopOffers = shop,
            Replacements = idleOwner ? _replacements.GetOffers(grid) : [],
            OwnershipRevision = outpost.OwnershipRevision,
            DrydockExtraCompanies = outpost.DrydockExtraCompanies.ToArray(),
            IsOwner = isOwner,
        }, actor);
        if (challenge != null)
            session!.ChallengeSent = true;
    }

    private void OnClaim(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlClaimMessage args)
    {
        if (!_depot.TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
            return;

        if (!_depot.TryGetActorCompany(args.Actor, out var company))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-no-company"), ent.Owner, args.Actor);
            return;
        }

        if (!_depot.TryStartClaim(ent, args.Actor, grid, outpost, company))
            return;

        UpdateUi(ent.Owner, args.Actor);
        _popup.PopupEntity(Loc.GetString("strategic-control-claim-started"), ent.Owner, args.Actor);
    }

    private void OnRelinquish(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlRelinquishMessage args)
    {
        if (!TryRequireIdleOwner(ent.Owner, args.Actor, out var grid, out var outpost))
        {
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        _depot.StartRelinquish(grid, outpost);
        UpdateUi(ent.Owner, args.Actor);
        _popup.PopupEntity(Loc.GetString("strategic-control-relinquish-started"), ent.Owner, args.Actor);
    }
}
