using System.Linq;
using Content.Server._Mono.Administration.Toolshed;
using Content.Server.Administration.Managers;
using Content.Server.Polymorph.Components;
using Content.Server.Polymorph.Systems;
using Content.Shared.Administration;
using Content.Shared.Polymorph;
using Robust.Shared.Audio;
using Robust.Shared.ContentPack;
using Robust.Shared.Prototypes;
using Robust.Shared.Spawners;
using Robust.Shared.Toolshed;

namespace Content.Server.Polymorph.Toolshed;

public sealed class PolymorphPlan<T>(T targets)
{
    public T Targets { get; } = targets;
    internal PolymorphConfiguration Config = new() { IgnoreAllowRepeatedMorphs = false };

    internal PolymorphConfiguration Snapshot() => Config with { CopiedComponents = [.. Config.CopiedComponents] };
}

public sealed partial class PolymorphCommand
{
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private IComponentFactory _components = default!;

    public enum SoundKind : byte { Path, Collection }
    public enum CopiedComponent : byte { LanguageKnowledge, LanguageSpeaker, Grammar }

    [CommandImplementation("begin")]
    public PolymorphPlan<EntityUid> Begin([PipedArgument] EntityUid target) => new(target);

    [CommandImplementation("begin")]
    public PolymorphPlan<IEnumerable<EntityUid>> Begin([PipedArgument] IEnumerable<EntityUid> targets) => new(targets.ToArray());

    [CommandImplementation("setproto"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetProto<T>([PipedArgument] PolymorphPlan<T> plan, EntProtoId entity)
    {
        plan.Config.Entity = entity;
        return plan;
    }

    [CommandImplementation("seteffect"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetEffect<T>(IInvocationContext ctx, [PipedArgument] PolymorphPlan<T> plan, EntProtoId effect)
    {
        if (_proto.TryIndex(effect, out var proto) && !proto.Abstract && proto.HasComp<TimedDespawnComponent>(_components))
            plan.Config.EffectProto = effect;
        else
            ctx.ReportInputError("mono-toolshed-poly-effect");
        return plan;
    }

    [CommandImplementation("setdelay"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetDelay<T>(IInvocationContext ctx, [PipedArgument] PolymorphPlan<T> plan, int seconds)
    {
        if (seconds < 0)
            ctx.ReportInputError("mono-toolshed-poly-time");
        else
            plan.Config.Delay = seconds;
        return plan;
    }

    [CommandImplementation("setduration"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetDuration<T>(IInvocationContext ctx, [PipedArgument] PolymorphPlan<T> plan, int seconds)
    {
        if (seconds < 0)
            ctx.ReportInputError("mono-toolshed-poly-time");
        else
            plan.Config.Duration = seconds;
        return plan;
    }

    [CommandImplementation("setcooldown"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetCooldown<T>(IInvocationContext ctx, [PipedArgument] PolymorphPlan<T> plan, float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0 || seconds > int.MaxValue)
            ctx.ReportInputError("mono-toolshed-poly-time");
        else
            plan.Config.Cooldown = TimeSpan.FromSeconds(seconds);
        return plan;
    }

    [CommandImplementation("setforced"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetForced<T>([PipedArgument] PolymorphPlan<T> plan, bool forced)
    {
        plan.Config.Forced = forced;
        return plan;
    }

    [CommandImplementation("settransferdamage"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetTransferDamage<T>([PipedArgument] PolymorphPlan<T> plan, bool transfer)
    {
        plan.Config.TransferDamage = transfer;
        return plan;
    }

    [CommandImplementation("settransfername"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetTransferName<T>([PipedArgument] PolymorphPlan<T> plan, bool transfer)
    {
        plan.Config.TransferName = transfer;
        return plan;
    }

    [CommandImplementation("settransferappearance"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetTransferAppearance<T>([PipedArgument] PolymorphPlan<T> plan, bool transfer)
    {
        plan.Config.TransferHumanoidAppearance = transfer;
        return plan;
    }

    [CommandImplementation("setinventory"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetInventory<T>(IInvocationContext ctx, [PipedArgument] PolymorphPlan<T> plan, PolymorphInventoryChange mode)
    {
        if (Enum.IsDefined(mode))
            plan.Config.Inventory = mode;
        else
            ctx.ReportInputError("mono-toolshed-poly-inventory");
        return plan;
    }

    [CommandImplementation("setrevertoncrit"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetRevertOnCrit<T>([PipedArgument] PolymorphPlan<T> plan, bool revert)
    {
        plan.Config.RevertOnCrit = revert;
        return plan;
    }

    [CommandImplementation("setrevertondeath"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetRevertOnDeath<T>([PipedArgument] PolymorphPlan<T> plan, bool revert)
    {
        plan.Config.RevertOnDeath = revert;
        return plan;
    }

    [CommandImplementation("setrevertondelete"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetRevertOnDelete<T>([PipedArgument] PolymorphPlan<T> plan, bool revert)
    {
        plan.Config.RevertOnDelete = revert;
        return plan;
    }

    [CommandImplementation("setrevertoneat"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetRevertOnEat<T>([PipedArgument] PolymorphPlan<T> plan, bool revert)
    {
        plan.Config.RevertOnEat = revert;
        return plan;
    }

    [CommandImplementation("setallowrepeats"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetAllowRepeats<T>([PipedArgument] PolymorphPlan<T> plan, bool allow)
    {
        plan.Config.AllowRepeatedMorphs = allow;
        return plan;
    }

    [CommandImplementation("setignoreallowrepeats"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetIgnoreAllowRepeats<T>([PipedArgument] PolymorphPlan<T> plan, bool ignore)
    {
        plan.Config.IgnoreAllowRepeatedMorphs = ignore;
        return plan;
    }

    [CommandImplementation("setentersound"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetEnterSound<T>(IInvocationContext ctx, [PipedArgument] PolymorphPlan<T> plan, SoundKind kind, string sound)
    {
        plan.Config.PolymorphSound = Sound(ctx, kind, sound);
        return plan;
    }

    [CommandImplementation("setexitsound"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetExitSound<T>(IInvocationContext ctx, [PipedArgument] PolymorphPlan<T> plan, SoundKind kind, string sound)
    {
        plan.Config.ExitPolymorphSound = Sound(ctx, kind, sound);
        return plan;
    }

    private SoundSpecifier? Sound(IInvocationContext ctx, SoundKind kind, string sound)
    {
        if (kind == SoundKind.Path && ToolshedInput.ValidSound(_resources, sound))
            return new SoundPathSpecifier(sound);
        if (kind == SoundKind.Collection && _proto.TryIndex<SoundCollectionPrototype>(sound, out var collection) &&
            collection.PickFiles.Count != 0)
            return new SoundCollectionSpecifier(sound);

        ctx.ReportInputError("mono-toolshed-poly-sound");
        return null;
    }

    [CommandImplementation("clearentersound"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> ClearEnterSound<T>([PipedArgument] PolymorphPlan<T> plan)
    {
        plan.Config.PolymorphSound = null;
        return plan;
    }

    [CommandImplementation("clearexitsound"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> ClearExitSound<T>([PipedArgument] PolymorphPlan<T> plan)
    {
        plan.Config.ExitPolymorphSound = null;
        return plan;
    }

    [CommandImplementation("setenterpopup"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetEnterPopup<T>(IInvocationContext ctx, [PipedArgument] PolymorphPlan<T> plan, string key)
    {
        plan.Config.EnterPopup = Popup(ctx, key);
        return plan;
    }

    [CommandImplementation("setexitpopup"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> SetExitPopup<T>(IInvocationContext ctx, [PipedArgument] PolymorphPlan<T> plan, string key)
    {
        plan.Config.ExitPopup = Popup(ctx, key);
        return plan;
    }

    private LocId? Popup(IInvocationContext ctx, string key)
    {
        if (key.Length == 0)
            return null;
        if (key.StartsWith("polymorph-", StringComparison.Ordinal) && key.Contains("-popup-", StringComparison.Ordinal) && Loc.HasString(key))
            return key;
        ctx.ReportInputError("mono-toolshed-poly-popup");
        return null;
    }

    [CommandImplementation("clearcopycomp"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> ClearCopied<T>([PipedArgument] PolymorphPlan<T> plan)
    {
        plan.Config.CopiedComponents.Clear();
        return plan;
    }

    [CommandImplementation("addcopycomp"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> AddCopied<T>(IInvocationContext ctx, [PipedArgument] PolymorphPlan<T> plan, CopiedComponent component)
    {
        if (Enum.IsDefined(component))
            plan.Config.CopiedComponents.Add(component.ToString());
        else
            ctx.ReportInputError("mono-toolshed-poly-copy");
        return plan;
    }

    [CommandImplementation("rmcopycomp"), TakesPipedTypeAsGeneric]
    public PolymorphPlan<T> RemoveCopied<T>(IInvocationContext ctx, [PipedArgument] PolymorphPlan<T> plan, CopiedComponent component)
    {
        if (Enum.IsDefined(component))
            plan.Config.CopiedComponents.Remove(component.ToString());
        else
            ctx.ReportInputError("mono-toolshed-poly-copy");
        return plan;
    }

    [CommandImplementation("finish"), TakesPipedTypeAsGeneric]
    public T Finish<T>([PipedArgument] PolymorphPlan<T> plan) => plan.Targets;

    private bool CanApply(IInvocationContext ctx, PolymorphConfiguration config)
    {
        if (ctx.Session is { } session ? !_admins.HasAdminFlag(session, AdminFlags.Spawn) : ctx.User != null)
        {
            ctx.ReportInputError("mono-toolshed-poly-denied");
            return false;
        }

        if (!string.IsNullOrEmpty(config.Entity.Id) && _proto.TryIndex(config.Entity, out var proto) && !proto.Abstract)
            return true;

        ctx.ReportInputError("mono-toolshed-poly-target");
        return false;
    }

    private EntityUid? Polymorph(Audit audit, EntityUid target, ProtoId<PolymorphPrototype> id)
    {
        _system ??= GetSys<PolymorphSystem>();
        var form = _proto.TryIndex(id, out var proto) ? _system.PolymorphEntity(target, proto.Configuration) : null;
        audit.Record(target, form != null, form);
        return form;
    }

    [CommandImplementation("apply")]
    public EntityUid Apply(IInvocationContext ctx, [PipedArgument] PolymorphPlan<EntityUid> plan)
    {
        ApplyGet(ctx, plan);
        return plan.Targets;
    }

    [CommandImplementation("apply")]
    public IEnumerable<EntityUid> Apply(IInvocationContext ctx, [PipedArgument] PolymorphPlan<IEnumerable<EntityUid>> plan)
    {
        ApplyGet(ctx, plan);
        return plan.Targets;
    }

    [CommandImplementation("applyget")]
    public EntityUid ApplyGet(IInvocationContext ctx, [PipedArgument] PolymorphPlan<EntityUid> plan)
    {
        using var audit = new Audit(AdminLogs, ctx, $"polymorph:apply {plan.Config.Entity}");
        if (!CanApply(ctx, plan.Config))
        {
            audit.Record(plan.Targets, false);
            return EntityUid.Invalid;
        }
        _system ??= GetSys<PolymorphSystem>();
        var form = _system.PolymorphEntity(plan.Targets, plan.Snapshot());
        audit.Record(plan.Targets, form != null, form);
        if (form != null)
            return form.Value;
        ctx.ReportInputError("mono-toolshed-poly-ineligible");
        return EntityUid.Invalid;
    }

    [CommandImplementation("applyget")]
    public IEnumerable<EntityUid> ApplyGet(IInvocationContext ctx, [PipedArgument] PolymorphPlan<IEnumerable<EntityUid>> plan)
    {
        using var audit = new Audit(AdminLogs, ctx, $"polymorph:apply {plan.Config.Entity}");
        var allowed = CanApply(ctx, plan.Config);
        _system ??= GetSys<PolymorphSystem>();
        var forms = new List<EntityUid>();
        foreach (var target in plan.Targets)
        {
            var form = allowed ? _system.PolymorphEntity(target, plan.Snapshot()) : null;
            audit.Record(target, form != null, form);
            if (form != null)
                forms.Add(form.Value);
        }
        return forms;
    }

    [CommandImplementation("addaction")]
    public PolymorphPlan<EntityUid> AddAction(IInvocationContext ctx, [PipedArgument] PolymorphPlan<EntityUid> plan, string id)
    {
        var allowed = CanApply(ctx, plan.Config);
        Run(ctx, $"polymorph:addaction {SafeId(id)} {plan.Config.Entity}", plan.Targets,
            uid => allowed && AddAction(ctx, uid, id, plan.Snapshot()));
        return plan;
    }

    [CommandImplementation("addaction")]
    public PolymorphPlan<IEnumerable<EntityUid>> AddAction(IInvocationContext ctx,
        [PipedArgument] PolymorphPlan<IEnumerable<EntityUid>> plan, string id)
    {
        var allowed = CanApply(ctx, plan.Config);
        Run(ctx, $"polymorph:addaction {SafeId(id)} {plan.Config.Entity}", plan.Targets,
            uid => allowed && AddAction(ctx, uid, id, plan.Snapshot()));
        return plan;
    }

    private bool AddAction(IInvocationContext ctx, EntityUid uid, string id, PolymorphConfiguration config)
    {
        _system ??= GetSys<PolymorphSystem>();
        if (ToolshedInput.ValidId(id) && !Deleted(uid) && _system.AddConfiguredAction(uid, id, config))
            return true;
        ctx.ReportInputError("mono-toolshed-poly-action");
        return false;
    }

    [CommandImplementation("rmaction")]
    public EntityUid RemoveAction(IInvocationContext ctx, [PipedArgument] EntityUid uid, string id)
        => Run(ctx, $"polymorph:rmaction {SafeId(id)}", uid, target => GetSys<PolymorphSystem>().RemoveConfiguredAction(target, id));

    [CommandImplementation("rmaction")]
    public IEnumerable<EntityUid> RemoveAction(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, string id)
        => Run(ctx, $"polymorph:rmaction {SafeId(id)}", targets, uid => GetSys<PolymorphSystem>().RemoveConfiguredAction(uid, id));

    [CommandImplementation("addactionproto")]
    public EntityUid AddPrototype(IInvocationContext ctx, [PipedArgument] EntityUid uid, ProtoId<PolymorphPrototype> id)
        => Run(ctx, $"polymorph:addactionproto {id}", uid, target => GetSys<PolymorphSystem>().SetPrototypeAction(target, id, true));

    [CommandImplementation("addactionproto")]
    public IEnumerable<EntityUid> AddPrototype(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, ProtoId<PolymorphPrototype> id)
        => Run(ctx, $"polymorph:addactionproto {id}", targets, uid => GetSys<PolymorphSystem>().SetPrototypeAction(uid, id, true));

    [CommandImplementation("rmactionproto")]
    public EntityUid RemovePrototype(IInvocationContext ctx, [PipedArgument] EntityUid uid, ProtoId<PolymorphPrototype> id)
        => Run(ctx, $"polymorph:rmactionproto {id}", uid, target => GetSys<PolymorphSystem>().SetPrototypeAction(target, id, false));

    [CommandImplementation("rmactionproto")]
    public IEnumerable<EntityUid> RemovePrototype(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, ProtoId<PolymorphPrototype> id)
        => Run(ctx, $"polymorph:rmactionproto {id}", targets, uid => GetSys<PolymorphSystem>().SetPrototypeAction(uid, id, false));

    [CommandImplementation("revert")]
    public EntityUid Revert(IInvocationContext ctx, [PipedArgument] EntityUid uid, int depth)
    {
        using var audit = new Audit(AdminLogs, ctx, $"polymorph:revert {depth}");
        return Revert(ctx, audit, uid, depth);
    }

    private EntityUid Revert(IInvocationContext ctx, Audit audit, EntityUid uid, int depth)
    {
        var target = uid;
        if (depth < 0)
        {
            audit.Record(target, false);
            ctx.ReportInputError("mono-toolshed-poly-depth");
            return uid;
        }

        _system ??= GetSys<PolymorphSystem>();
        while (depth-- > 0 && TryComp<PolymorphedEntityComponent>(uid, out var component))
        {
            if (EntityManager.IsQueuedForDeletion(uid) || _system.Revert((uid, component)) is not { } parent || parent == uid)
            {
                audit.Record(target, false, uid);
                return EntityUid.Invalid;
            }
            uid = parent;
        }
        audit.Record(target, target != uid, uid);
        return uid;
    }

    [CommandImplementation("revert")]
    public IEnumerable<EntityUid> Revert(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, int depth)
    {
        using var audit = new Audit(AdminLogs, ctx, $"polymorph:revert {depth}");
        return targets.ToArray().Select(uid => Revert(ctx, audit, uid, depth)).ToArray();
    }

    [CommandImplementation("reset")]
    public EntityUid Reset(IInvocationContext ctx, [PipedArgument] EntityUid uid) => Revert(ctx, uid, int.MaxValue);

    [CommandImplementation("reset")]
    public IEnumerable<EntityUid> Reset(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets)
        => Revert(ctx, targets, int.MaxValue);
}
