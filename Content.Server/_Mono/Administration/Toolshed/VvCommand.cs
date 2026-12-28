using System.Linq;
using Content.Server.Administration;
using Content.Shared._Mono.Administration.Toolshed;
using Content.Shared.Administration;
using Robust.Shared.Toolshed;
using Robust.Shared.Toolshed.Errors;
using Robust.Shared.Toolshed.Syntax;

namespace Content.Server._Mono.Administration.Toolshed;

[ToolshedCommand, AdminCommand(AdminFlags.VarEdit)]
public sealed partial class VvCommand : AuditedToolshedCommand
{
    [Dependency] private IEntityNetworkManager _network = default!;

    public enum EntityField : byte
    {
        Name,
        Description,
        Prototype,
        Paused,
        LocalPosition,
        LocalRotation,
    }

    public enum TextField : byte
    {
        Name,
        Description,
    }

    private bool Send(IInvocationContext ctx, EntityUid uid)
    {
        if (ctx.Session is not { } admin)
        {
            ctx.ReportError(new NotForServerConsoleError());
            return false;
        }
        if (Deleted(uid))
            return false;
        _network.SendSystemNetworkMessage(new InspectEntityEvent(EntityManager.GetNetEntity(uid)), admin.Channel);
        return true;
    }

    [CommandImplementation("open")]
    public EntityUid Open(IInvocationContext ctx, [PipedArgument] EntityUid uid)
        => Run(ctx, "vv:open request", uid, target => Send(ctx, target));

    [CommandImplementation("open")]
    public IEnumerable<EntityUid> Open(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets)
    {
        var entities = targets.Distinct().Take(9).ToArray();
        if (entities.Length > 8)
        {
            new Audit(AdminLogs, ctx, "vv:open request (too many targets)").Record(null, false);
            ctx.ReportInputError("mono-toolshed-vv-too-many");
            return [];
        }
        return Run(ctx, "vv:open request", entities, uid => Send(ctx, uid));
    }

    [CommandImplementation("read")]
    public EntityUid Read(IInvocationContext ctx, [PipedArgument] EntityUid uid, EntityField field)
    {
        using var audit = new Audit(AdminLogs, ctx, $"vv:read {field}");
        ctx.WriteLine(GetField(ctx, audit, uid, field)?.ToString() ?? string.Empty);
        return uid;
    }

    [CommandImplementation("rsave")]
    public string Save(IInvocationContext ctx, [PipedArgument] EntityUid uid, EntityField field)
    {
        using var audit = new Audit(AdminLogs, ctx, $"vv:rsave {field}");
        return GetField(ctx, audit, uid, field)?.ToString() ?? string.Empty;
    }

    [CommandImplementation("rsaveraw")]
    public object? SaveRaw(IInvocationContext ctx, [PipedArgument] EntityUid uid, EntityField field)
    {
        using var audit = new Audit(AdminLogs, ctx, $"vv:rsaveraw {field}");
        return GetField(ctx, audit, uid, field);
    }

    private object? GetField(IInvocationContext ctx, Audit audit, EntityUid uid, EntityField field)
    {
        if (!TryComp<MetaDataComponent>(uid, out var meta) || !Enum.IsDefined(field))
        {
            audit.Record(uid, false);
            ctx.ReportInputError("mono-toolshed-vv-field");
            return null;
        }

        audit.Record(uid, true);
        return field switch
        {
            EntityField.Name => meta.EntityName,
            EntityField.Description => meta.EntityDescription,
            EntityField.Prototype => meta.EntityPrototype?.ID,
            EntityField.Paused => meta.EntityPaused,
            EntityField.LocalPosition => Transform(uid).LocalPosition,
            EntityField.LocalRotation => Transform(uid).LocalRotation,
            _ => null,
        };
    }

    [CommandImplementation("write")]
    public EntityUid Write(IInvocationContext ctx, [PipedArgument] EntityUid uid, TextField field, string value)
        => Run(ctx, $"vv:write {field}", uid, target => SetText(ctx, target, field, value));

    private bool SetText(IInvocationContext ctx, EntityUid uid, TextField field, string value)
    {
        if (!TryComp<MetaDataComponent>(uid, out var meta) || !Enum.IsDefined(field) ||
            string.IsNullOrWhiteSpace(value) || value.Length > (field == TextField.Name ? 64 : 512) ||
            value.Any(char.IsControl) || value.Contains('[') || value.Contains(']'))
        {
            ctx.ReportInputError("mono-toolshed-vv-text");
            return false;
        }

        var metadata = GetSys<MetaDataSystem>();
        if (field == TextField.Name)
            metadata.SetEntityName(uid, value, meta);
        else
            metadata.SetEntityDescription(uid, value, meta);
        return field == TextField.Name ? meta.EntityName == value : meta.EntityDescription == value;
    }

    [CommandImplementation("owrite")]
    public EntityUid WriteVariable(IInvocationContext ctx, [PipedArgument] EntityUid uid, TextField field, VarRef<string> value)
        => Run(ctx, $"vv:owrite {field}", uid, target => value.Evaluate(ctx) is { } text && SetText(ctx, target, field, text));

    [CommandImplementation("read")]
    public IEnumerable<EntityUid> Read(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, EntityField field)
    {
        using var audit = new Audit(AdminLogs, ctx, $"vv:read {field}");
        var entities = targets.ToArray();
        foreach (var uid in entities)
            ctx.WriteLine(GetField(ctx, audit, uid, field)?.ToString() ?? string.Empty);
        return entities;
    }

    [CommandImplementation("rsave")]
    public IEnumerable<string> Save(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, EntityField field)
    {
        using var audit = new Audit(AdminLogs, ctx, $"vv:rsave {field}");
        return targets.Select(uid => GetField(ctx, audit, uid, field)?.ToString() ?? string.Empty).ToArray();
    }

    [CommandImplementation("rsaveraw")]
    public IEnumerable<object?> SaveRaw(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, EntityField field)
    {
        using var audit = new Audit(AdminLogs, ctx, $"vv:rsaveraw {field}");
        return targets.Select(uid => GetField(ctx, audit, uid, field)).ToArray();
    }

    [CommandImplementation("write")]
    public IEnumerable<EntityUid> Write(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, TextField field, string value)
        => Run(ctx, $"vv:write {field}", targets, uid => SetText(ctx, uid, field, value));
}
