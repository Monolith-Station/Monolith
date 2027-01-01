using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Content.Server.NPC.HTN.PrimitiveTasks;
using PlanResult = (bool Valid, System.Collections.Generic.Dictionary<string, object>? Effects);

namespace Content.Server._Mono.Expeditions;

public abstract partial class ExpeditionOperator : HTNOperator
{
    private static Task<PlanResult> Accepted { get; } = Task.FromResult<PlanResult>((true, null));
    private static Task<PlanResult> Rejected { get; } = Task.FromResult<PlanResult>((false, null));

    protected abstract bool CanPlan(NPCBlackboard blackboard);

    public sealed override Task<PlanResult> Plan(NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        try
        {
            return CanPlan(blackboard) ? Accepted : Rejected;
        }
        catch (Exception e)
        {
            var failed = AsyncTaskMethodBuilder<PlanResult>.Create();
            failed.SetException(e);
            return failed.Task;
        }
    }
}
