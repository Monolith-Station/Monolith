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
            var key = view.Targets[target.Id].Key;
            if (view.Context.Load.Arms.Find(a => a.Key == key) is not { } arm)
                return;
            var preview = new LoadPlan(new HullLoading([arm], []),
                new LoadingRack([], load.StockItem is { } ammo ? [ammo] : []), []);
            if (!TryPlanArmaments(preview, load, out _))
                return;
            if (source == LoadSource.Purchase && offer.Unit is "round" or "missile")
                available = target.Capacity - target.Quantity;
        }
        else if (load.Supply is { } item)
        {
            if (item.Part?.Melted == true || item.Solution is { Reagents.Count: 0 })
                return;
            if (item.Stack != null || item.Solution != null)
            {
                var key = view.Targets[target.Id].Key;
                if (view.Context.Load.Engineering.Find(m => m.Key == key) is not { } original)
                    return;
                var machine = original.CopyForPlanning();
                var preview = new LoadPlan(new HullLoading([], [machine]), new LoadingRack([], [], [item]), []);
                if (!PlanStockSupply(preview, load, key, machine))
                    return;
            }
        }
        else if (target.Kind is "Material" or "Reagent")
            available = target.Capacity - target.Quantity;
        if (available > 0)
            view.Choices.Add(new LoadChoice(ChoiceTarget(target, source), offer.ID, load.Product, source, stockId, available, offer.Unit, price));
    }

    private static string ChoiceTarget(LoadTarget target, LoadSource source)
        => source == LoadSource.Stock && target.Kind == "Reactor" ? target.Group : target.Id;

    private bool ResolveLine(LoadingView view, LoadRequest request, out ResolvedLoad load, out LoadCost cost)
    {
        load = default!;
        cost = default!;
        if (string.IsNullOrEmpty(request.TargetId) || request.TargetId.Length > 24 || request.OfferId is not { Length: > 0 and <= 128 } ||
            request.StockId is { Length: > 24 } || !view.Targets.TryGetValue(request.TargetId, out var entry))
            return false;
        SupplyEntry? selected = null;
        if (request.StockId is { } token && !view.Stock.TryGetValue(token, out selected))
            return false;
        return TryResolveLoadingOffer(view.Context.Outpost, entry.Target, request, selected, out load, out _) &&
               TryPriceLoading(view.Context.Outpost, load, out cost, out _);
    }

    private static LoadPlan Draft(LoadingContext context)
    {
        var rack = context.Rack;
        var hull = new HullLoading(new(context.Load.Arms), new(context.Load.Engineering));
        return new LoadPlan(hull, rack?.Draft() ?? new LoadingRack([], []), []);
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
            var targetId = ChoiceTarget(load.Target, request.Source);
            var choice = view.Choices.Find(c => c.TargetId == targetId && c.OfferId == request.OfferId &&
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
                if (request.Source == LoadSource.Stock)
                {
                    if (plan.Hull.Engineering.Find(m => m.Key == host) is not { } machine || !PlanStockSupply(plan, load, key, machine))
                        return false;
                }
                else if (!TryPlanEngineeringAt(plan, load, key, out _))
                    return false;
            }
            plan.Costs.Add(cost);
        }
        return ValidLoading(plan.Hull, view.Context.Hull.Hardpoints) &&
            (view.Context.Rack == null || ValidRack(plan.Rack, view.Context.Stock));
    }

    private bool StockExchange(LoadingView view, List<LoadRequest> requests, LoadPlan plan)
    {
        return view.Context.Rack is { } rack && plan.Rack.SupplyCount <= rack.SupplyCount &&
               requests.All(r => r is { Source: LoadSource.Stock, Quantity: 1, StockId: not null }) &&
               plan.Costs.All(c => c is { Cash: 0, Fee: 0, Resources.Count: 0 });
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
            PlanOrder(view, quote.Lines, out var plan) && StockExchange(view, quote.Lines, plan) && CommitStock(ent.Owner, context, plan))
        {
            PlayConfirmSound(args.Actor, ent.Owner, ent.Comp);
            Log.Info($"{ToPrettyString(args.Actor)} loaded {quote.Lines.Count} supplies from stock at {ToPrettyString(ent.Owner)}.");
        }
        else
        {
            _popup.PopupEntity(Loc.GetString("drydock-quote-failed"), ent.Owner, args.Actor);
            PlayDenySound(args.Actor, ent.Owner, ent.Comp);
        }
        SendLoadout(ent.Owner, args.Actor, args.HullId);
    }
}
