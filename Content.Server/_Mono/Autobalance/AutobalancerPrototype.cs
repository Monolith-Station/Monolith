using Content.Shared.Roles;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Server._Mono.Autobalance;

[Prototype]
public sealed partial class AutobalancerPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = string.Empty;

    /// <summary>
    /// All of the comparisons ran by this autobalancer. The Key department is the department whose comparisons are ran if a player attempts to join it; this is intentionally one-way.
    /// </summary>
    [DataField]
    public Dictionary<ProtoId<DepartmentPrototype>, List<AutobalancerDepartmentComparison>> Comparisons = new();

    /// <summary>
    /// Defines jobs with special weight when considering total population; if not defined here, it is assumed to be worth 1.
    /// </summary>
    [DataField]
    public Dictionary<ProtoId<JobPrototype>, int> JobWeights = new();
}

[DataDefinition]
[Serializable, NetSerializable]
public sealed partial class AutobalancerDepartmentComparison
{
    /// <summary>
    /// The department to compare against.
    /// </summary>
    [DataField(required: true)]
    public ProtoId<DepartmentPrototype> Department;

    /// <summary>
    /// Allow joining this department only if the current player count does not exceed (the player count of the compared department)/PlayerRatio + Leeway.
    /// </summary>
    [DataField]
    public float PlayerRatio = 1f;

    /// <summary>
    /// How forgiving is the autobalancer to allowing a faction to grow beyond autobalancer limits? (With leeway 0 and ratio 1:1, once the departments are equal nobody can join.)
    /// </summary>
    [DataField]
    public int Leeway = 1;

    /// <summary>
    /// Jobs which can always join regardless of department playercounts; usually reserved for faction leaders (Colonel, Vizier, Godfather, etc.)
    /// </summary>
    [DataField]
    public List<ProtoId<JobPrototype>> ExemptJobs = new();

    /// <summary>
    /// Message to display to the user if they fail this comparison.
    /// </summary>
    [DataField]
    public LocId ComparisonFailureMessage = "autobalance-team-full";
}
