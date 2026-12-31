using Content.Server.Station.Systems;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Station;

[RegisterComponent, Access(typeof(StationJobsSystem))]
public sealed partial class PopulationJobSlotsComponent : Component
{
    /// <summary>
    /// Latejoin job to scale, capped by its mid-round slots in StationJobs.
    /// </summary>
    [DataField(required: true)]
    public ProtoId<JobPrototype> Job;

    [DataField(required: true)]
    public int PlayersPerSlot;

    [DataField]
    public int MinSlots;

    /// <summary>
    /// Filled and reserved slots, including any above the current population limit.
    /// </summary>
    [ViewVariables]
    public int Claimed;
}
