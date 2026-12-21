using System.Linq;
using Content.Shared._Mono.Sector.Drydock;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private sealed record LoadingQuote(Guid Id, List<LoadRequest> Lines, TimeSpan Expires);

    private void AddChoice(LoadingView view, LoadTarget target, DrydockLoadingOfferPrototype offer, string? stockId)
    {
        var source = stockId == null ? LoadSource.Purchase : LoadSource.Stock;
        var request = new LoadRequest(target.Id, offer.ID, source, 1, stockId);
        if (!ResolveLine(view, request, out var load, out var price))
            return;
        var available = 1;
        if (target.Kind == "Gun")
        {
            var draft = Draft(view.Context);
            if (!TryPlanArmaments(draft, load, out _))
                return;
            if (source == LoadSource.Purchase && offer.Unit is "round" or "missile")
                available = target.Capacity - target.Quantity;
        }
        else if (target.Kind is "Material" or "Reagent")
            available = target.Capacity - target.Quantity;
        if (available > 0)
            view.Choices.Add(new LoadChoice(target.Id, offer.ID, load.Product, source, stockId, available, offer.Unit, price));
    }

    private bool ResolveLine(LoadingView view, LoadRequest request, out ResolvedLoad load, out LoadCost cost)
    {
        load = default!;
        cost = default!;
        if (string.IsNullOrEmpty(request.TargetId) || request.TargetId.Length > 24 || request.OfferId is not { Length: > 0 and <= 128 } ||
            request.StockId is { Length: > 24 } || !view.Targets.TryGetValue(request.TargetId, out var entry) ||
            !TryResolveLoadingOffer(view.Context.Outpost, entry.Target, request, out load, out _))
            return false;
        if (request.StockId is { } token)
        {
            if (view.Context.Rack is not { } rack || !view.Ammo.TryGetValue(token, out var index) || (uint) index >= rack.Ammo.Count)
                return false;
            load = load with { StockItem = rack.Ammo[index] };
        }
        return TryPriceLoading(load, out cost, out _);
    }

    private static LoadPlan Draft(LoadingContext context)
    {
        var rack = context.Rack;
        var hull = new HullLoading(new(context.Load.Arms), new(context.Load.Engineering));
        return new LoadPlan(hull, rack == null ? new LoadingRack([], []) : new LoadingRack(new(rack.Guns), new(rack.Ammo)), []);
    }

    private bool PlanOrder(LoadingView view, List<LoadRequest> requests, out LoadPlan plan)
    {
        plan = Draft(view.Context);
        if (requests is not { Count: > 0 and <= 49 })
            return false;
        var visited = new HashSet<string>();
        var selected = new HashSet<string>();
        var machines = new HashSet<LoadKey>();
        long cash = 0;
        foreach (var request in requests)
        {
            if (request == null || !visited.Add(request.TargetId) ||
                request.StockId != null && !selected.Add(request.StockId) ||
                !ResolveLine(view, request, out var load, out var cost))
                return false;
            var choice = view.Choices.Find(c => c.TargetId == request.TargetId && c.OfferId == request.OfferId &&
                c.Source == request.Source && c.StockId == request.StockId);
            if (choice == null || choice.Product != load.Product || request.Quantity > choice.Available ||
                (long) choice.Cost.Cash * request.Quantity != cost.Cash || choice.Cost.Fee != cost.Fee ||
                choice.Cost.Resources.Count != cost.Resources.Count || choice.Cost.Resources.Any(pair =>
                    (long) pair.Value * request.Quantity != cost.Resources.GetValueOrDefault(pair.Key)))
                return false;
            cash += (long) cost.Cash + cost.Fee;
            if (cash > int.MaxValue)
                return false;
            if (load.Target.Kind == "Gun")
            {
                if (!TryPlanArmaments(plan, load, out _))
                    return false;
            }
            else
            {
                var key = view.Targets[request.TargetId].Key;
                var host = key.Kind == EngineeringReactor ? key with { Path = "0" } : key;
                if (machines.Add(host))
                {
                    var index = plan.Hull.Engineering.FindIndex(m => m.Key == host);
                    if (index < 0)
                        return false;
                    plan.Hull.Engineering[index] = plan.Hull.Engineering[index].CopyForPlanning();
                }
                if (!TryPlanEngineeringAt(plan, load, key, out _))
                    return false;
            }
            plan.Costs.Add(cost);
        }
        return ValidLoading(plan.Hull, view.Context.Hull.Hardpoints) &&
            (view.Context.Rack == null || ValidRack(plan.Rack, view.Context.Stock));
    }

    private bool StockExchange(LoadingView view, List<LoadRequest> requests, LoadPlan plan)
    {
        if (requests.Count != 1 || requests[0] is not { Source: LoadSource.Stock, Quantity: 1 } request ||
            plan.Costs[0] is not { Cash: 0, Fee: 0, Resources.Count: 0 } || view.Context.Rack == null)
            return false;
        var target = view.Targets[request.TargetId].Target;
        return target.Host is "WeaponTurretDravon" or "WeaponTurretDravonFlak";
    }

    private void OnQuote(Entity<DrydockTerminalComponent> ent, ref DrydockQuoteRequest args)
    {
        var key = (ent.Owner, args.Actor);
        var reply = new DrydockQuoteMessage
        {
            HullId = args.HullId,
            Revision = args.Revision,
            Error = "drydock-quote-failed",
        };
        if (_loadingViews.TryGetValue(key, out var view))
        {
            view.Quote = null;
            if (ResolveLoading(ent.Owner, args.Actor, args.HullId) is { } context && CurrentLoading(view, context, args.Revision) &&
                PlanOrder(view, args.Requests, out var plan))
            {
                reply.Costs = plan.Costs;
                reply.Error = "drydock-loading-paused";
                if (StockExchange(view, args.Requests, plan))
                {
                    view.Quote = new LoadingQuote(Guid.NewGuid(), new(args.Requests), _timing.CurTime + TimeSpan.FromSeconds(30));
                    reply.Quote = view.Quote.Id;
                    reply.Error = string.Empty;
                    reply.Payer = Loc.GetString(context.Hull.Personal ? "drydock-personal-stock" : "drydock-company-stock");
                }
            }
        }
        if (!_ui.IsUiOpen(ent.Owner, DrydockUiKey.Key, args.Actor))
            return;
        _ui.ServerSendUiMessage(ent.Owner, DrydockUiKey.Key, reply, args.Actor);
        if (view != null && view.Revision == args.Revision && reply.Costs.Count == 0)
            SendLoadout(ent.Owner, args.Actor, args.HullId);
    }

    private void OnConfirmLoading(Entity<DrydockTerminalComponent> ent, ref DrydockConfirmMessage args)
    {
        if (!_loadingViews.Remove((ent.Owner, args.Actor), out var view))
            return;
        if (view.Quote is { } quote && args.Quote == quote.Id && quote.Expires >= _timing.CurTime &&
            ResolveLoading(ent.Owner, args.Actor, args.HullId) is { } context && CurrentLoading(view, context, args.Revision) &&
            PlanOrder(view, quote.Lines, out var plan) && StockExchange(view, quote.Lines, plan))
        {
            SetLoading(context.Hull, plan.Hull);
            SetRack(context.Stock, plan.Rack);
            PlayConfirmSound(args.Actor, ent.Owner, ent.Comp);
            Log.Info($"{ToPrettyString(args.Actor)} loaded {quote.Lines[0].OfferId} from stock at {ToPrettyString(ent.Owner)}.");
        }
        else
        {
            _popup.PopupEntity(Loc.GetString("drydock-quote-failed"), ent.Owner, args.Actor);
            PlayDenySound(args.Actor, ent.Owner, ent.Comp);
        }
        SendLoadout(ent.Owner, args.Actor, args.HullId);
    }
}
