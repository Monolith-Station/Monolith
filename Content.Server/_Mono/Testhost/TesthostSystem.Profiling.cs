using System.Linq;
using Robust.Shared.Profiling;

namespace Content.Server._Mono.Testhost;

public sealed partial class TesthostSystem
{
    [Dependency] private ProfManager _profiler = default!;
    private long _lastSample;
    private TimeSpan _nextReport;
    private int _slowTicks;
    private float _worst;
    private string _breakdown = string.Empty;

    private void CheckTickTime(TimeSpan now)
    {
        if (!_profiler.IsEnabled || _profiler.GetStringIdx("Tick") is not { } tick)
            return;

        ref var buffer = ref _profiler.Buffer;
        var end = buffer.LogWriteOffset;
        var first = Math.Max(0, end - buffer.LogBuffer.Length);
        var budget = _timing.TickPeriod.TotalMilliseconds;
        for (var i = Math.Max(first, _lastSample); i < end; i++)
        {
            ref var entry = ref buffer.Log(i);
            if (entry.Type != ProfLogType.GroupEnd || entry.GroupEnd.StringId != tick || entry.GroupEnd.StartIndex < first)
                continue;

            var elapsed = entry.GroupEnd.Value.TimeAllocSample.Time * 1000;
            if (elapsed <= budget)
                continue;
            _slowTicks++;
            if (elapsed <= _worst)
                continue;

            _worst = elapsed;
            var start = entry.GroupEnd.StartIndex;
            var times = new List<(string Name, float Ms)>();
            var outside = elapsed;
            for (var j = start + 1; j < i; j++)
            {
                ref var sample = ref buffer.Log(j);
                if (sample.Type == ProfLogType.Value && sample.Value.Value.Type == ProfValueType.TimeAllocSample)
                {
                    var ms = sample.Value.Value.TimeAllocSample.Time * 1000;
                    if (ms >= 0.5f)
                        times.Add((_profiler.GetString(sample.Value.StringId), ms));
                }
                else if (sample.Type == ProfLogType.GroupEnd)
                {
                    var name = _profiler.GetString(sample.GroupEnd.StringId);
                    if (name is not ("Systems" or "Events" or "QueueDel" or "ComponentCull"))
                        continue;
                    var ms = sample.GroupEnd.Value.TimeAllocSample.Time * 1000;
                    outside -= ms;
                    if (name != "Systems" && ms >= 0.5f)
                        times.Add((name, ms));
                }
            }

            if (outside >= 0.5f)
                times.Add(("outside ECS", outside));
            _breakdown = $"tick {buffer.Log(start + 1).Value.Value.Int64}: " + string.Join(", ",
                times.OrderByDescending(t => t.Ms).Take(4).Select(t => $"{t.Name} {t.Ms:F1}ms"));
        }

        _lastSample = end;
        if (now < _nextReport)
            return;

        if (_slowTicks > 0)
            Log.Warning($"{_slowTicks} ticks over {budget:F1}ms. Worst {_worst:F1}ms, {_breakdown}");
        _nextReport = now + TimeSpan.FromSeconds(1);
        _slowTicks = 0;
        _worst = 0;
    }
}
