using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Containers;
using Robust.Shared.Toolshed;

namespace Content.Server._Mono.Administration.Toolshed;

[ToolshedCommand, AdminCommand(AdminFlags.Fun)]
public sealed class ContainerCommand : AuditedToolshedCommand
{
    public record struct ContainerRef(EntityUid Owner, string Id);

    private bool Create(IInvocationContext ctx, EntityUid target, string id)
    {
        var containers = GetSys<SharedContainerSystem>();
        if (Deleted(target) || !ToolshedInput.ValidId(id) || containers.TryGetContainer(target, id, out _))
        {
            ctx.ReportInputError("mono-toolshed-bad-slot");
            return false;
        }
        containers.MakeContainer<ContainerSlot>(target, id);
        return true;
    }

    [CommandImplementation("createslot")]
    public EntityUid CreateSlot(IInvocationContext ctx, [PipedArgument] EntityUid target, string id)
        => Run(ctx, $"container:createslot {SafeId(id)}", target, uid => Create(ctx, uid, id));

    [CommandImplementation("createslot")]
    public IEnumerable<EntityUid> CreateSlot(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, string id)
        => Run(ctx, $"container:createslot {SafeId(id)}", targets, uid => Create(ctx, uid, id));

    [CommandImplementation("get")]
    public ContainerRef Get(IInvocationContext ctx, [PipedArgument] EntityUid target, string id)
    {
        using var audit = new Audit(AdminLogs, ctx, $"container:get {SafeId(id)}");
        var found = ToolshedInput.ValidId(id) && GetSys<SharedContainerSystem>().TryGetContainer(target, id, out _);
        audit.Record(target, found);
        if (!found)
            ctx.ReportInputError("mono-toolshed-no-container");
        return new ContainerRef(target, id);
    }

    private bool TryInsert(IInvocationContext ctx, EntityUid target, string id, EntityUid item)
    {
        var containers = GetSys<SharedContainerSystem>();
        if (Deleted(item) || item == target || !ToolshedInput.ValidId(id) ||
            !containers.TryGetContainer(target, id, out var container) || !containers.Insert(item, container))
        {
            ctx.ReportInputError("mono-toolshed-insert-failed");
            return false;
        }
        return true;
    }

    [CommandImplementation("insertentity")]
    public ContainerRef InsertEntity(IInvocationContext ctx, [PipedArgument] ContainerRef target, EntityUid item)
    {
        InsertEntity(ctx, target.Owner, target.Id, item);
        return target;
    }

    [CommandImplementation("insertentity")]
    public EntityUid InsertEntity(IInvocationContext ctx, [PipedArgument] EntityUid target, string id, EntityUid item)
        => Run(ctx, $"container:insertentity {SafeId(id)} {item}", target, owner => TryInsert(ctx, owner, id, item));

    [CommandImplementation("insertentity")]
    public IEnumerable<EntityUid> InsertEntity(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets,
        string id, EntityUid item)
        => Run(ctx, $"container:insertentity {SafeId(id)} {item}", targets, owner => TryInsert(ctx, owner, id, item));

    [CommandImplementation("insert")]
    public EntityUid Insert(IInvocationContext ctx, [PipedArgument] EntityUid item, string id, EntityUid target)
    {
        Run(ctx, $"container:insert {SafeId(id)} {target}", item, uid => TryInsert(ctx, target, id, uid));
        return target;
    }

    [CommandImplementation("insert")]
    public IEnumerable<EntityUid> Insert(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> items, string id,
        EntityUid target)
    {
        var result = Run(ctx, $"container:insert {SafeId(id)} {target}", items, uid => TryInsert(ctx, target, id, uid));
        Array.Fill(result, target);
        return result;
    }
}
