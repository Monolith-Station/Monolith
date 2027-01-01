using Content.Server.Administration;
using Content.Shared.Administration;
using Content.Shared.NPC.Prototypes;
using Content.Shared.NPC.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Toolshed;

namespace Content.Server._Mono.Administration.Toolshed;

[ToolshedCommand, AdminCommand(AdminFlags.Fun)]
public sealed class FactionCommand : AuditedToolshedCommand
{
    private bool SetFaction(EntityUid uid, ProtoId<NpcFactionPrototype> faction, bool add)
    {
        if (Deleted(uid))
            return false;

        var factions = GetSys<NpcFactionSystem>();
        if (add)
            factions.AddFaction(uid, faction);
        else
            factions.RemoveFaction(uid, faction);
        return true;
    }

    private bool ClearFactions(EntityUid uid)
    {
        if (Deleted(uid))
            return false;
        GetSys<NpcFactionSystem>().ClearFactions(uid);
        return true;
    }

    private bool SetHostile(EntityUid uid, EntityUid target, bool hostile)
    {
        if (Deleted(uid) || hostile && (uid == target || Deleted(target)))
            return false;

        var factions = GetSys<NpcFactionSystem>();
        if (hostile)
            factions.AggroEntity(uid, target);
        else
            factions.DeAggroEntity(uid, target);
        return true;
    }

    private bool SetIgnored(EntityUid uid, EntityUid target, bool ignored)
    {
        if (Deleted(uid) || ignored && (uid == target || Deleted(target)))
            return false;

        var factions = GetSys<NpcFactionSystem>();
        if (ignored)
            factions.IgnoreEntity(uid, target);
        else
            factions.UnignoreEntity(uid, target);
        return true;
    }

    [CommandImplementation("add")]
    public EntityUid Add(IInvocationContext ctx, [PipedArgument] EntityUid uid, ProtoId<NpcFactionPrototype> faction)
        => Run(ctx, $"faction:add {faction}", uid, ent => SetFaction(ent, faction, true));

    [CommandImplementation("remove")]
    public EntityUid Remove(IInvocationContext ctx, [PipedArgument] EntityUid uid, ProtoId<NpcFactionPrototype> faction)
        => Run(ctx, $"faction:remove {faction}", uid, ent => SetFaction(ent, faction, false));

    [CommandImplementation("clear")]
    public EntityUid Clear(IInvocationContext ctx, [PipedArgument] EntityUid uid)
        => Run(ctx, "faction:clear", uid, ClearFactions);

    [CommandImplementation("aggro")]
    public EntityUid Aggro(IInvocationContext ctx, [PipedArgument] EntityUid uid, EntityUid target)
        => Run(ctx, $"faction:aggro {target}", uid, ent => SetHostile(ent, target, true));

    [CommandImplementation("deaggro")]
    public EntityUid DeAggro(IInvocationContext ctx, [PipedArgument] EntityUid uid, EntityUid target)
        => Run(ctx, $"faction:deaggro {target}", uid, ent => SetHostile(ent, target, false));

    [CommandImplementation("ignore")]
    public EntityUid Ignore(IInvocationContext ctx, [PipedArgument] EntityUid uid, EntityUid target)
        => Run(ctx, $"faction:ignore {target}", uid, ent => SetIgnored(ent, target, true));

    [CommandImplementation("unignore")]
    public EntityUid Unignore(IInvocationContext ctx, [PipedArgument] EntityUid uid, EntityUid target)
        => Run(ctx, $"faction:unignore {target}", uid, ent => SetIgnored(ent, target, false));

    [CommandImplementation("add")]
    public IEnumerable<EntityUid> Add(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, ProtoId<NpcFactionPrototype> faction)
        => Run(ctx, $"faction:add {faction}", targets, uid => SetFaction(uid, faction, true));

    [CommandImplementation("remove")]
    public IEnumerable<EntityUid> Remove(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, ProtoId<NpcFactionPrototype> faction)
        => Run(ctx, $"faction:remove {faction}", targets, uid => SetFaction(uid, faction, false));

    [CommandImplementation("clear")]
    public IEnumerable<EntityUid> Clear(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets)
        => Run(ctx, "faction:clear", targets, ClearFactions);

    [CommandImplementation("aggro")]
    public IEnumerable<EntityUid> Aggro(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, EntityUid target)
        => Run(ctx, $"faction:aggro {target}", targets, uid => SetHostile(uid, target, true));

    [CommandImplementation("deaggro")]
    public IEnumerable<EntityUid> DeAggro(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, EntityUid target)
        => Run(ctx, $"faction:deaggro {target}", targets, uid => SetHostile(uid, target, false));

    [CommandImplementation("ignore")]
    public IEnumerable<EntityUid> Ignore(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, EntityUid target)
        => Run(ctx, $"faction:ignore {target}", targets, uid => SetIgnored(uid, target, true));

    [CommandImplementation("unignore")]
    public IEnumerable<EntityUid> Unignore(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, EntityUid target)
        => Run(ctx, $"faction:unignore {target}", targets, uid => SetIgnored(uid, target, false));
}
