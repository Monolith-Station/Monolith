using Content.Server._Mono.Drone.Components;
using Content.Server.StationEvents.Events;
using Content.Shared.GameTicking;
using Robust.Server.GameObjects;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Drone.EntitySystems;

public sealed partial class DeleteNearbyDronesSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private LinkedLifecycleGridSystem _lifecycleGridSystem = default!;
    [Dependency] private TransformSystem _xform = default!;

    private TimeSpan _lastUpdate = TimeSpan.Zero;
    private TimeSpan _interval = TimeSpan.FromSeconds(1);

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
    }

    private void OnRoundRestart(RoundRestartCleanupEvent ev)
    {
        _lastUpdate = TimeSpan.Zero;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_lastUpdate + _interval > _timing.CurTime) // don't do a nested eqe every frame, maybe?
            return;

        _lastUpdate = _timing.CurTime;

        var gridQuery = EntityQueryEnumerator<DeleteNearbyDronesComponent>();
        while (gridQuery.MoveNext(out var gridUid, out var delComp))
        {
            var effectiveDistance = _xform.GetWorldPosition(gridUid);
            if (effectiveDistance.Length() > delComp.MaximumFunctionalDistance)
                continue;
            var droneQuery = EntityQueryEnumerator<HostileDroneGridComponent>();
            while (droneQuery.MoveNext(out var droneUid, out _))
            {
                var distance = effectiveDistance - _xform.GetWorldPosition(droneUid);
                if (distance.Length() > delComp.Distance)
                    continue;
                _lifecycleGridSystem.UnparentPlayersFromGrid(droneUid, true, false); // this also handles deleting the drone lmao
            }
        }
    }
}