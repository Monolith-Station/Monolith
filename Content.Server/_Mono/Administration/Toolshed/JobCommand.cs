using Content.Server.Administration;
using Content.Server.Roles;
using Content.Server.Roles.Jobs;
using Content.Shared.Administration;
using Content.Shared.Mind;
using Content.Shared.Roles;
using Content.Shared.Roles.Jobs;
using Robust.Shared.Prototypes;
using Robust.Shared.Toolshed;

namespace Content.Server._Mono.Administration.Toolshed;

[ToolshedCommand, AdminCommand(AdminFlags.Admin)]
public sealed partial class JobCommand : AuditedToolshedCommand
{
    [Dependency] private IPrototypeManager _prototypes = default!;

    [CommandImplementation("set")]
    public EntityUid Set(IInvocationContext ctx, [PipedArgument] EntityUid target, ProtoId<JobPrototype> job)
        => Run(ctx, $"job:set {job}", target, uid => SetJob(ctx, uid, job, false));

    [CommandImplementation("delset")]
    public EntityUid Replace(IInvocationContext ctx, [PipedArgument] EntityUid target, ProtoId<JobPrototype> job)
        => Run(ctx, $"job:delset {job}", target, uid => SetJob(ctx, uid, job, true));

    [CommandImplementation("set")]
    public IEnumerable<EntityUid> Set(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, ProtoId<JobPrototype> job)
        => Run(ctx, $"job:set {job}", targets, uid => SetJob(ctx, uid, job, false));

    [CommandImplementation("delset")]
    public IEnumerable<EntityUid> Replace(IInvocationContext ctx, [PipedArgument] IEnumerable<EntityUid> targets, ProtoId<JobPrototype> job)
        => Run(ctx, $"job:delset {job}", targets, uid => SetJob(ctx, uid, job, true));

    private bool SetJob(IInvocationContext ctx, EntityUid target, ProtoId<JobPrototype> job, bool replace)
    {
        if (!_prototypes.TryIndex(job, out _) || !GetSys<SharedMindSystem>().TryGetMind(target, out var mindId, out var mind))
        {
            ctx.ReportInputError("mono-toolshed-no-job-target");
            return false;
        }

        if (replace)
            GetSys<RoleSystem>().MindRemoveRole<JobRoleComponent>((mindId, mind));
        var jobs = GetSys<JobSystem>();
        jobs.MindAddJob(mindId, job.Id);
        return jobs.MindHasJobWithId(mindId, job.Id);
    }
}
