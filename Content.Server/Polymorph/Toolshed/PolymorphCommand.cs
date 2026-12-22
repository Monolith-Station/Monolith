using Content.Server.Administration;
using Content.Server._Mono.Administration.Toolshed; // Mono
using Content.Server.Polymorph.Systems;
using Content.Shared.Administration;
using Content.Shared.Polymorph;
using Robust.Shared.Prototypes;
using Robust.Shared.Toolshed;

namespace Content.Server.Polymorph.Toolshed;

/// <summary>
///     Mono - Polymorphs the given entity(s) into the target morph.
/// </summary>
[ToolshedCommand, AdminCommand(AdminFlags.Fun)]
public sealed partial class PolymorphCommand : AuditedToolshedCommand
{
    private PolymorphSystem? _system;
    [Dependency] private IPrototypeManager _proto = default!;

    [CommandImplementation("proto")]
    public EntityUid? Polymorph(IInvocationContext ctx, [PipedArgument] EntityUid input, ProtoId<PolymorphPrototype> protoId)
    {
        using var audit = new Audit(AdminLogs, ctx, $"polymorph:proto {protoId}");
        return Polymorph(audit, input, protoId);
    }

    [CommandImplementation("proto")]
    public IEnumerable<EntityUid> Polymorph(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> input, ProtoId<PolymorphPrototype> protoId)
    {
        using var audit = new Audit(AdminLogs, ctx, $"polymorph:proto {protoId}");
        foreach (var uid in input)
        {
            if (Polymorph(audit, uid, protoId) is { } form)
                yield return form;
        }
    }
}
