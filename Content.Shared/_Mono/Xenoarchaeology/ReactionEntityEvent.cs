using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;

namespace Content.Shared.Chemistry;

[ByRefEvent]
public record struct ReactionEntityEvent(ReactionMethod Method, ReagentPrototype Reagent, ReagentQuantity ReagentQuantity, Solution? Source);
