using Content.Server.Administration;
using Content.Shared.Administration;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Toolshed;

namespace Content.Server._Mono.Administration.Toolshed;

[ToolshedCommand, AdminCommand(AdminFlags.Fun)]
public sealed class MobThresholdCommand : AuditedToolshedCommand
{
    private bool SetThreshold(IInvocationContext ctx, EntityUid uid, FixedPoint2 damage, MobState state)
    {
        if (!HasComp<DamageableComponent>(uid) || state is < MobState.Alive or > MobState.Dead ||
            (state == MobState.Alive ? damage != 0 : damage <= 0))
        {
            ctx.ReportInputError("mono-toolshed-bad-threshold");
            return false;
        }

        var thresholds = GetSys<MobThresholdSystem>();
        if (TryComp<MobThresholdsComponent>(uid, out var existing) &&
            (state == MobState.Critical && thresholds.TryGetThresholdForState(uid, MobState.Dead, out var dead, existing) && damage >= dead ||
             state == MobState.Dead && thresholds.TryGetThresholdForState(uid, MobState.Critical, out var crit, existing) && damage <= crit))
        {
            ctx.ReportInputError("mono-toolshed-bad-threshold");
            return false;
        }

        EnsureComp<MobStateComponent>(uid);
        var component = existing ?? EnsureComp<MobThresholdsComponent>(uid);
        if (existing == null && state != MobState.Alive)
            thresholds.SetMobStateThreshold(uid, 0, MobState.Alive, component);
        thresholds.SetMobStateThreshold(uid, damage, state, component);
        return true;
    }

    [CommandImplementation("initialize")]
    public EntityUid Initialize(IInvocationContext ctx, [PipedArgument] EntityUid uid, FixedPoint2 damage, MobState state)
        => Run(ctx, $"mobthreshold:initialize {damage} {state}", uid, target => SetThreshold(ctx, target, damage, state));

    [CommandImplementation("initialize")]
    public IEnumerable<EntityUid> Initialize(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets,
        FixedPoint2 damage, MobState state)
        => Run(ctx, $"mobthreshold:initialize {damage} {state}", targets, uid => SetThreshold(ctx, uid, damage, state));
}
