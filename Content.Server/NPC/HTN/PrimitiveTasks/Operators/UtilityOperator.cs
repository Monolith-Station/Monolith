using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC.Queries;
using Content.Server.NPC.Systems;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators;

/// <summary>
/// Utilises a <see cref="UtilityQueryPrototype"/> to determine the best target and sets it to the Key.
/// </summary>
public sealed partial class UtilityOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;

    [DataField("key")] public string Key = "Target";

    /// <summary>
    /// The EntityCoordinates of the specified target.
    /// </summary>
    [DataField("keyCoordinates")]
    public string KeyCoordinates = "TargetCoordinates";

    [DataField("proto", required: true)]
    public ProtoId<UtilityQueryPrototype> Prototype = string.Empty;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        // Mono Start
        var result = await PlanTarget(blackboard);
        return (result.Valid, result.Effects ?? new Dictionary<string, object>());
    }

    internal async ValueTask<(bool Valid, Dictionary<string, object>? Effects)> PlanTarget(NPCBlackboard blackboard)
    {
        var target = _entManager.System<NPCUtilitySystem>().GetHighest(blackboard, Prototype);
        if (!target.IsValid())
            return (false, null);
        // Mono End

        var effects = new Dictionary<string, object>()
        {
            {Key, target},
            {KeyCoordinates, new EntityCoordinates(target, Vector2.Zero)}
        };

        return (true, effects);
    }
}
