using Content.Server._Mono.Station;
using Content.Server.Station.Components;
using Content.Shared.Roles;
using Robust.Shared.Enums;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server.Station.Systems;

public sealed partial class StationJobsSystem
{
    public override void Shutdown()
    {
        _player.PlayerStatusChanged -= OnPopulationChanged;
        base.Shutdown();
    }

    private void OnPopulationChanged(object? sender, SessionStatusEventArgs args)
    {
        if (args.NewStatus is not (SessionStatus.Connected or SessionStatus.Disconnected))
            return;

        var query = EntityQueryEnumerator<PopulationJobSlotsComponent, StationJobsComponent>();
        while (query.MoveNext(out var scaling, out var jobs))
            UpdatePopulationSlots(jobs, scaling);
    }

    private bool TrySetPopulationSlots(EntityUid station, StationJobsComponent jobs, ProtoId<JobPrototype> job, int slots)
    {
        return TryComp<PopulationJobSlotsComponent>(station, out var scaling) && scaling.Job == job &&
               UpdatePopulationSlots(jobs, scaling, slots);
    }

    private bool UpdatePopulationSlots(StationJobsComponent jobs, PopulationJobSlotsComponent scaling, int? requested = null)
    {
        if (scaling.PlayersPerSlot <= 0 || !jobs.SetupAvailableJobs.TryGetValue(scaling.Job, out var setup) ||
            setup[1] < scaling.MinSlots || !jobs.JobList.TryGetValue(scaling.Job, out var slots) || slots is not { } current)
            return false;

        if (requested is { } target)
            scaling.Claimed = Math.Max(0, scaling.Claimed + current - target);

        var capacity = Math.Clamp(_player.PlayerCount / scaling.PlayersPerSlot, scaling.MinSlots, setup[1]);
        var available = Math.Max(0, capacity - scaling.Claimed);
        if (available != current)
        {
            jobs.JobList[scaling.Job] = available;
            jobs.TotalJobs += available - current;
            UpdateJobsAvailable();
        }
        return true;
    }
}
