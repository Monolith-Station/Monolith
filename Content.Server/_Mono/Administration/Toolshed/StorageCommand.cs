using System.Linq;
using Content.Server.Administration;
using Content.Shared.Administration;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.Containers;
using Robust.Shared.Toolshed;

namespace Content.Server._Mono.Administration.Toolshed;

public sealed class StorageLayout<T>(T targets)
{
    public T Targets { get; } = targets;
    internal List<Box2i> Boxes { get; } = [];
}

[ToolshedCommand, AdminCommand(AdminFlags.Debug)]
public sealed class Box2IConstructorCommand : ToolshedCommand
{
    [CommandImplementation("new")]
    public StorageLayout<EntityUid> New([PipedArgument] EntityUid target) => new(target);

    [CommandImplementation("new")]
    public StorageLayout<IEnumerable<EntityUid>> New([PipedArgument] IEnumerable<EntityUid> targets) => new(targets.ToArray());

    [CommandImplementation("add"), TakesPipedTypeAsGeneric]
    public StorageLayout<T> Add<T>(IInvocationContext ctx, [PipedArgument] StorageLayout<T> layout,
        int left, int bottom, int right, int top)
    {
        if (left < 0 || bottom < 0 || right < left || top < bottom || right >= 32 || top >= 32 || layout.Boxes.Count >= 64)
            ctx.ReportInputError("mono-toolshed-bad-grid");
        else
            layout.Boxes.Add(new Box2i(left, bottom, right, top));

        return layout;
    }

    [CommandImplementation("clean"), TakesPipedTypeAsGeneric]
    public T Clean<T>([PipedArgument] StorageLayout<T> layout) => layout.Targets;
}

[ToolshedCommand, AdminCommand(AdminFlags.Debug)]
public sealed class StorageCommand : AuditedToolshedCommand
{
    [CommandImplementation("reshape")]
    public EntityUid Reshape(IInvocationContext ctx, [PipedArgument] StorageLayout<EntityUid> layout)
        => Run(ctx, $"storage:reshape ({layout.Boxes.Count} boxes)", layout.Targets, uid => Reshape(ctx, uid, layout.Boxes));

    [CommandImplementation("reshape")]
    public IEnumerable<EntityUid> Reshape(IInvocationContext ctx, [PipedArgument] StorageLayout<IEnumerable<EntityUid>> layout)
        => Run(ctx, $"storage:reshape ({layout.Boxes.Count} boxes)", layout.Targets, uid => Reshape(ctx, uid, layout.Boxes));

    private bool Reshape(IInvocationContext ctx, EntityUid uid, List<Box2i> boxes)
    {
        if (boxes.Count == 0 || !TryComp<StorageComponent>(uid, out var storage) || storage.Container == null)
        {
            ctx.ReportInputError("mono-toolshed-no-layout");
            return false;
        }

        GetSys<SharedContainerSystem>().EmptyContainer(storage.Container);
        if (storage.Container.Count != 0)
        {
            ctx.ReportInputError("mono-toolshed-storage-occupied");
            return false;
        }

        GetSys<SharedUserInterfaceSystem>().CloseUi(uid, StorageComponent.StorageUiKey.Key);
        storage.Grid = [.. boxes];
        storage.SavedLocations.Clear();
        EntityManager.Dirty(uid, storage);
        GetSys<SharedStorageSystem>().UpdateAppearance((uid, storage, null));
        return true;
    }
}
