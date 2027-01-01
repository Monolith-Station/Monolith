using System.Linq;
using Content.Server._Mono.Administration.Toolshed;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.Prototypes;
using Robust.Shared.Containers;
using Robust.Shared.Toolshed;

namespace Content.Server.Administration.Toolshed;

public sealed partial class SolutionCommand
{
    private bool Adjust(IInvocationContext ctx, Audit audit, SolutionRef reference, ProtoId<ReagentPrototype> reagent, FixedPoint2 amount)
    {
        var solution = reference.Solution;
        if (solution.Comp is not { Deleted: false } || EntityManager.IsQueuedForDeletion(solution.Owner) ||
            !TryComp<ContainedSolutionComponent>(solution.Owner, out var relation) ||
            Get(relation.Container, relation.ContainerName) != reference)
        {
            audit.Record(solution.Owner, false);
            ctx.ReportInputError("mono-toolshed-no-solution");
            return false;
        }

        _solutionContainer ??= GetSys<SharedSolutionContainerSystem>();
        var actual = FixedPoint2.Zero;
        if (amount > 0)
            _solutionContainer.TryAddReagent(solution, reagent, amount, out actual);
        else if (amount < 0)
        {
            actual = -solution.Comp.Solution.RemoveReagent(reagent.Id, -amount);
            if (actual < 0)
                _solutionContainer.UpdateChemicals(solution);
        }
        audit.RecordAdjustment(relation.Container, solution.Owner, amount, actual);
        return true;
    }

    [CommandImplementation("create")]
    public SolutionRef Create(IInvocationContext ctx, [PipedArgument] EntityUid uid, string name,
        [CommandArgument] int capacity = 0)
    {
        using var audit = new Audit(AdminLogs, ctx, $"solution:create {SafeId(name)} {capacity}");
        return Create(ctx, audit, uid, name, capacity);
    }

    [CommandImplementation("create")]
    public IEnumerable<SolutionRef> Create(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets,
        string name, [CommandArgument] int capacity = 0)
    {
        using var audit = new Audit(AdminLogs, ctx, $"solution:create {SafeId(name)} {capacity}");
        return targets.Select(uid => Create(ctx, audit, uid, name, capacity)).Where(s => s.Solution.Owner.IsValid()).ToArray();
    }

    private SolutionRef Create(IInvocationContext ctx, Audit audit, EntityUid uid, string name, int capacity)
    {
        _solutionContainer ??= GetSys<SharedSolutionContainerSystem>();
        if (Deleted(uid) || !ToolshedInput.ValidId(name) || capacity is < 0 or > 1000000 ||
            GetSys<SharedContainerSystem>().TryGetContainer(uid, $"solution@{name}", out _) ||
            !_solutionContainer.EnsureSolutionEntity(uid, name, out var solution, capacity))
        {
            audit.Record(uid, false);
            ctx.ReportInputError("mono-toolshed-solution-create");
            return default;
        }

        audit.Record(uid, true, solution.Value.Owner);
        return new SolutionRef(solution.Value);
    }

    [CommandImplementation("delete")]
    public EntityUid Delete(IInvocationContext ctx, [PipedArgument] EntityUid uid, string name)
        => Run(ctx, $"solution:delete {SafeId(name)}", uid, owner => RemoveSolution(ctx, owner, name));

    [CommandImplementation("delete")]
    public IEnumerable<EntityUid> Delete(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, string name)
        => Run(ctx, $"solution:delete {SafeId(name)}", targets, owner => RemoveSolution(ctx, owner, name));

    [CommandImplementation("delete")]
    public EntityUid Delete(IInvocationContext ctx, [PipedArgument] SolutionRef solution)
        => Delete(ctx, (SolutionRef?) solution);

    [CommandImplementation("delete")]
    public EntityUid Delete(IInvocationContext ctx, [PipedArgument] SolutionRef? solution)
    {
        using var audit = new Audit(AdminLogs, ctx, "solution:delete");
        return Delete(ctx, audit, solution);
    }

    [CommandImplementation("delete")]
    public IEnumerable<EntityUid> Delete(IInvocationContext ctx, [PipedArgument] IEnumerable<SolutionRef> solutions)
    {
        using var audit = new Audit(AdminLogs, ctx, "solution:delete");
        return solutions.ToArray().Select(s => Delete(ctx, audit, s)).ToArray();
    }

    private EntityUid Delete(IInvocationContext ctx, Audit audit, SolutionRef? solution)
    {
        if (solution is { } reference && TryComp<ContainedSolutionComponent>(reference.Solution.Owner, out var relation) &&
            Get(relation.Container, relation.ContainerName) == reference)
        {
            var owner = relation.Container;
            audit.Record(reference.Solution.Owner, RemoveSolution(ctx, owner, relation.ContainerName, reference), owner);
            return owner;
        }

        audit.Record(solution?.Solution.Owner, false);
        ctx.ReportInputError("mono-toolshed-no-solution");
        return EntityUid.Invalid;
    }

    private bool RemoveSolution(IInvocationContext ctx, EntityUid owner, string name, SolutionRef? reference = null)
    {
        var containers = GetSys<SharedContainerSystem>();
        var id = $"solution@{name}";
        if (reference == null && ToolshedInput.ValidId(name))
            reference = Get(owner, name);
        if (reference is not { } solution || !containers.TryGetContainer(owner, id, out var slot) || slot is not ContainerSlot single ||
            single.ContainedEntity != solution.Solution.Owner || !HasComp<ContainedSolutionComponent>(solution.Solution.Owner))
        {
            ctx.ReportInputError("mono-toolshed-no-solution");
            return false;
        }

        Del(solution.Solution.Owner);
        if (slot.Count == 0 && containers.TryGetContainer(owner, id, out var current) && current == slot)
            containers.ShutdownContainer(slot);
        return Deleted(solution.Solution.Owner);
    }
}
