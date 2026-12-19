using Content.Server.Shuttles.Components;
using Content.Shared._Mono.Grid;
using Robust.Shared.Player;

namespace Content.Server.Shuttles.Systems;

public sealed partial class ThrusterSystem
{
    private TimeSpan _nextBurnCheck;

    private void UpdateBurnAudio(TimeSpan now)
    {
        if (now < _nextBurnCheck)
            return;
        _nextBurnCheck = now + TimeSpan.FromSeconds(0.06);
        var thrusters = GetEntityQuery<ThrusterComponent>();
        var query = EntityQueryEnumerator<ShuttleComponent>();
        while (query.MoveNext(out var grid, out var shuttle))
        {
            if (shuttle.ThrustDirections == DirectionFlag.None && shuttle.BurnCount == 0)
                continue;
            var count = 0;
            var total = 0;
            for (var i = 0; i < shuttle.LinearThrusters.Length; i++)
            {
                if (((int) shuttle.ThrustDirections & (1 << i)) == 0)
                    continue;
                foreach (var uid in shuttle.LinearThrusters[i])
                {
                    if (!thrusters.TryGetComponent(uid, out var thruster) || !thruster.IsOn)
                        continue;
                    total += thruster.BurnPitch;
                    count++;
                }
            }
            var pitch = count > 0 ? (byte) (total / count) : (byte) 0;
            var size = (byte) Math.Min(count, 12);
            if (shuttle.BurnCount == size && shuttle.BurnPitch == pitch && (size == 0 || now < shuttle.NextBurnSync))
                continue;
            shuttle.BurnCount = size;
            shuttle.BurnPitch = pitch;
            shuttle.NextBurnSync = now + TimeSpan.FromSeconds(1);
            var crew = Filter.BroadcastGrid(grid);
            if (crew.Count > 0)
                RaiseNetworkEvent(new ShipBurnEvent(GetNetEntity(grid), size, pitch), crew);
        }
    }
}
