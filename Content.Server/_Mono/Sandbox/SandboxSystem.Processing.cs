using Content.Server._Mono.Maintenance;
using Content.Shared._Mono.Sandbox;

namespace Content.Server._Mono.Sandbox;

public sealed partial class SandboxSystem
{
    private List<SandboxFlight> _missions = new();
    private Dictionary<EntityUid, int> _capacity = new();
    private Dictionary<EntityUid, int> _load = new();
    private TimeSpan _nextProcessing;

    private void UpdateProcessing()
    {
        _capacity.Clear();
        _load.Clear();
        var servers = EntityQueryEnumerator<SandboxServerComponent, TransformComponent>();
        while (servers.MoveNext(out var uid, out var server, out var xform))
        {
            if (!xform.Anchored || xform.GridUid is not { } grid || EntityManager.IsQueuedForDeletion(uid) ||
                !_power.IsPowered(uid) || TryComp<MachineMaintenanceComponent>(uid, out var maintenance) && maintenance.Due)
                continue;
            _capacity[grid] = _capacity.GetValueOrDefault(grid) + server.Capacity;
        }
        foreach (var flight in _missions)
        {
            var grid = flight.Host;
            var load = _load.GetValueOrDefault(grid) + flight.Load;
            _load[grid] = load;
            flight.Offline = load > _capacity.GetValueOrDefault(grid);
        }
    }

    private bool CanProcess(EntityUid host, SandboxCosts costs, SandboxPlan plan, List<EntityUid> selection,
        SandboxRound[]? rounds, out int perMissile)
    {
        perMissile = costs.PerMissile(plan.Mode, plan.Link, plan.Weave, plan.Loiter, plan.Route.Length > 0,
            plan.Tracks.Length > 0, plan.Company != null, selection.Count);
        UpdateProcessing();
        var load = _load.GetValueOrDefault(host) + perMissile * selection.Count;
        for (var i = 0; i < selection.Count; i++)
        {
            if (rounds != null)
                load += costs.Defense(rounds[i]);
            else
            {
                var missile = Comp<SandboxMissileComponent>(selection[i]);
                load += costs.Defense(missile.Round) - missile.Load;
            }
        }
        return load <= _capacity.GetValueOrDefault(host);
    }
}
