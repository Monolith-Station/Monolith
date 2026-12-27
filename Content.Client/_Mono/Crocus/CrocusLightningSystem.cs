using Content.Client.Light;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._Mono.Crocus;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Crocus;

public sealed partial class CrocusLightningSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();
        UpdatesAfter.Add(typeof(LightCycleSystem));
    }

    public override void Update(float frameTime)
    {
        if (!_timing.IsFirstTimePredicted)
            return;

        var query = EntityQueryEnumerator<CrocusLightningComponent, CEZMapNetworkComponent>();
        while (query.MoveNext(out var flash, out var network))
        {
            var elapsed = _timing.CurTime - flash.Strike;
            if (elapsed < TimeSpan.Zero || elapsed >= flash.Duration)
                continue;

            var strength = flash.Flash.A * (1f - (float) (elapsed / flash.Duration));
            foreach (var map in network.ZLevels.Values)
            {
                if (TryComp<MapLightComponent>(map, out var light))
                    light.AmbientLightColor = Color.InterpolateBetween(light.AmbientLightColor, flash.Flash.WithAlpha(1f), strength);
            }
        }
    }
}
