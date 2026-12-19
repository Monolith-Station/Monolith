using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Shared._Mono.PowerTransmission;

public abstract class SharedPowerTransmissionLaserSystem : EntitySystem
{
    [Dependency] protected readonly IGameTiming Timing = default!;

    protected Entity<PowerTransmissionBeamComponent> SpawnBeam(EntityUid map, Vector2 start, Vector2 end,
        NetEntity startEmitter, NetEntity endEmitter)
    {
        var uid = PredictedSpawnAttachedTo("PowerTransmissionBeam", new EntityCoordinates(map, (start + end) * 0.5f));
        var beam = Comp<PowerTransmissionBeamComponent>(uid);
        beam.Start = start;
        beam.End = end;
        beam.StartEmitter = startEmitter;
        beam.EndEmitter = endEmitter;
        beam.StartedAt = Timing.CurTime;
        Dirty(uid, beam);
        return (uid, beam);
    }

    protected void CutBeam(Entity<PowerTransmissionBeamComponent> beam)
    {
        beam.Comp.CutAt = Timing.CurTime;
        Dirty(beam);
    }
}
