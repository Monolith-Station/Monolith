using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;

namespace Content.Server._Mono.Plumbing;

public sealed partial class PlumbingSystem
{
    private void OnReactorOverflow(Entity<PlumbingReactorComponent> ent, ref SolutionContainerOverflowEvent args)
    {
        if (args.Handled || ent.Comp.ReactionInputs.Count == 0 || args.SolutionHolder.Name != ent.Comp.BufferSolutionName)
            return;

        args.SolutionHolder.AddSolution(args.Overflow, _prototypes);
        args.Handled = true;
    }

    private static FixedPoint2 ReactorProductAmount(PlumbingReactorComponent reactor, ReagentQuantity entry)
    {
        if (reactor.ReactionInputs.Count == 0)
            return FixedPoint2.Zero;

        foreach (var input in reactor.ReactionInputs)
        {
            if (input.Reagent == entry.Reagent)
                return FixedPoint2.Max(entry.Quantity - input.Quantity, FixedPoint2.Zero);
        }

        return entry.Quantity;
    }

    private bool CanChangeReactorTarget(Entity<PlumbingReactorComponent> ent, EntityUid actor, Solution buffer,
        string? reagent = null, FixedPoint2 target = default)
    {
        var loaded = FixedPoint2.Zero;
        foreach (var entry in buffer.Contents)
        {
            if (reagent != null && entry.Reagent.Prototype != reagent)
                continue;

            var product = ReactorProductAmount(ent.Comp, entry);
            if (product > 0 && target > 0)
            {
                _popup.PopupEntity(Loc.GetString("plumbing-reactor-product-pending"), ent, actor);
                return false;
            }

            loaded += entry.Quantity - product;
        }

        if (target >= loaded)
            return true;

        var message = target > 0
            ? Loc.GetString("plumbing-reactor-target-minimum", ("amount", loaded))
            : Loc.GetString("plumbing-reactor-input-loaded");
        _popup.PopupEntity(message, ent, actor);
        return false;
    }
}
