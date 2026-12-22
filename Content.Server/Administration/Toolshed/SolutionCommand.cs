using Content.Server.Chemistry.Containers.EntitySystems;
using Content.Shared.Administration;
using Content.Server._Mono.Administration.Toolshed; // Mono
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Chemistry.EntitySystems;
using Robust.Shared.Toolshed;
using Robust.Shared.Toolshed.Syntax;
using Robust.Shared.Toolshed.TypeParsers;
using System.Linq;
using Robust.Shared.Prototypes;

namespace Content.Server.Administration.Toolshed;

// Mono
[ToolshedCommand, AdminCommand(AdminFlags.Debug)]
public sealed partial class SolutionCommand : AuditedToolshedCommand
{
    private SharedSolutionContainerSystem? _solutionContainer;

    [CommandImplementation("get")]
    public SolutionRef? Get([PipedArgument] EntityUid input, string name)
    {
        _solutionContainer ??= GetSys<SharedSolutionContainerSystem>();

        if (_solutionContainer.TryGetSolution(input, name, out var solution))
            return new SolutionRef(solution.Value);

        return null;
    }

    [CommandImplementation("get")]
    public IEnumerable<SolutionRef> Get([PipedArgument] IEnumerable<EntityUid> input, string name)
    {
        return input.Select(x => Get(x, name)).Where(x => x is not null).Cast<SolutionRef>();
    }

    [CommandImplementation("adjreagent")]
    public SolutionRef AdjReagent(
            IInvocationContext ctx,
            [PipedArgument] SolutionRef input,
            ProtoId<ReagentPrototype> proto,
            FixedPoint2 amount
        )
    {
        using var audit = new Audit(AdminLogs, ctx, $"solution:adjreagent {proto} {amount}");
        return Adjust(ctx, audit, input, proto, amount) ? input : default;
    }

    [CommandImplementation("adjreagent")]
    public IEnumerable<SolutionRef> AdjReagent(
            IInvocationContext ctx,
            [PipedArgument] IEnumerable<SolutionRef> input,
            ProtoId<ReagentPrototype> name,
            FixedPoint2 amount
        )
    {
        using var audit = new Audit(AdminLogs, ctx, $"solution:adjreagent {name} {amount}");
        foreach (var reference in input)
        {
            if (Adjust(ctx, audit, reference, name, amount))
                yield return reference;
        }
    }
}

public readonly record struct SolutionRef(Entity<SolutionComponent> Solution)
{
    public override string ToString()
    {
        return Solution.Comp is { Deleted: false } ? $"{Solution.Owner} {Solution.Comp.Solution}" : Loc.GetString("mono-toolshed-no-solution"); // Mono
    }
}
