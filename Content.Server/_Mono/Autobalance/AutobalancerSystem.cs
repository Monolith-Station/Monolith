using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Server.GameTicking;
using Content.Shared._Mono.Autobalance;
using Content.Shared._Mono.CCVar;
using Content.Shared.GameTicking;
using Content.Shared.Mind;
using Content.Shared.Roles;
using Content.Shared.Roles.Jobs;
using Robust.Server.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Configuration;
using Robust.Shared.Player;
using Content.Shared.Preferences;
using Content.Server.Preferences.Managers;

namespace Content.Server._Mono.Autobalance;

public sealed partial class AutobalancerSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IServerPreferencesManager _prefsManager = default!;
    [Dependency] private SharedJobSystem _job = default!;

    private Dictionary<ProtoId<DepartmentPrototype>, int> CountAliveByFaction(AutobalancerPrototype autobalancer)
    {
        var result = new Dictionary<ProtoId<DepartmentPrototype>, int>();
        var query = EntityQueryEnumerator<MindComponent>();

        while (query.MoveNext(out var mindId, out var mind))
        {
            if (mind.OwnedEntity == null)
                continue;

            if (!_job.MindTryGetJobId(mindId, out var jobProtoId))
                continue;

            if (!_job.TryGetDepartment(jobProtoId!.Value, out var department))
                continue;

            if (!result.ContainsKey(department.ID))
                result[department.ID] = 0;

            result[department.ID] += GetJobWeight(jobProtoId.Value, autobalancer);
        }

        return result;
    }

    private int GetJobWeight(ProtoId<JobPrototype> jobId, AutobalancerPrototype autobalancer)
    {
        int jobWeight;
        if (!autobalancer.JobWeights.TryGetValue(jobId, out jobWeight))
            jobWeight = 1;

        return jobWeight;
    }

    public ProtoId<JobPrototype>? GetPreferredJob(ICommonSession session)
    {
        var profile = (HumanoidCharacterProfile)_prefsManager.GetPreferences(session.UserId).SelectedCharacter;
        var jobPriorities = profile.JobPriorities;

        ProtoId<JobPrototype>? bestJob = null;
        JobPriority bestPriority = JobPriority.Never;

        foreach (var (jobId, priority) in jobPriorities)
        {
            if (priority == JobPriority.Never)
                continue;

            if (priority > bestPriority)
            {
                bestPriority = priority;
                bestJob = jobId;
            }
        }

        if (bestJob == null)
            return null;

        return bestJob.Value;
    }
    public bool CanJoinDepartment(ProtoId<JobPrototype>? jobId, ProtoId<AutobalancerPrototype>? autobalancerId, [NotNullWhen(false)] out LocId? failureMessage)
    {
        failureMessage = null;

        if (!_cfg.GetCVar(MonoCVars.AutobalanceEnabled) // cvar disabled so yes you can join we don't care
            || !_proto.TryIndex(autobalancerId, out var autobalancerProto) // there is no autobalancer for this preset
            || jobId == null) // readying up with no strictly defined high-priority job, sure, whatever.
            return true;

        var job = jobId.Value;

        var isRoundStarted = _ticker.RunLevel != GameRunLevel.PreRoundLobby;
        var applicableComparisonLists = autobalancerProto.Comparisons.Where(kvp => _job.TryGetPrimaryDepartment(jobId, out var departmentProto) && departmentProto.ID == kvp.Key);

        foreach (var comparisonList in applicableComparisonLists)
        {
            foreach (var comparison in comparisonList.Value)
            {
                if (comparison.ExemptJobs.Contains(job))
                    continue;

                var population = isRoundStarted ? CountAliveByFaction(autobalancerProto) : CountReadyByFaction(autobalancerProto);
                var ourPop = 0;
                population.TryGetValue(comparisonList.Key, out ourPop);
                var comparedPop = 0;
                population.TryGetValue(comparisonList.Key, out comparedPop);

                if (ourPop >= Math.Floor(comparedPop / comparison.PlayerRatio) + comparison.Leeway)
                {
                    failureMessage = comparison.ComparisonFailureMessage;
                    return false;
                }
            }
        }

        return true;
    }

    private Dictionary<ProtoId<DepartmentPrototype>, int> CountReadyByFaction(AutobalancerPrototype autobalancer)
    {
        var result = new Dictionary<ProtoId<DepartmentPrototype>, int>();

        foreach (var (userId, status) in _ticker.PlayerGameStatuses)
        {
            if (status != PlayerGameStatus.ReadyToPlay)
                continue;

            if (!_playerManager.TryGetSessionById(userId, out var session))
                continue;

            var jobId = GetPreferredJob(session);
            var departmentId = GetPreferredDepartment(jobId);
            if (jobId == null || departmentId == null)
                continue;

            if (!result.ContainsKey(departmentId))
                result[departmentId] = 0;

            result[departmentId] += GetJobWeight(jobId.Value, autobalancer);
        }

        return result;
    }

    private string? GetPreferredDepartment(ProtoId<JobPrototype>? preferredJob)
    {
        if (preferredJob != null && _job.TryGetDepartment(preferredJob, out var department))
            return department.ID;

        return null;
    }
}
