using Content.Client.Light;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._Mono.Crocus;
using Robust.Client.GameStates;
using Robust.Client.Timing;
using Robust.Shared.Map.Components;

namespace Content.Client._Mono.Crocus;

public sealed partial class CrocusLightningSystem : EntitySystem
{
    [Dependency] private IClientGameTiming _timing = default!;
    [Dependency] private CrocusAmbienceSystem _ambience = default!;

    private EntityUid? _active;
    private TimeSpan _strike;
    private TimeSpan _started;

    public override void Initialize()
    {
        base.Initialize();
        UpdatesAfter.Add(typeof(LightCycleSystem));
        SubscribeLocalEvent<CrocusLightningComponent, AfterAutoHandleStateEvent>(OnStrike);
    }

    private void OnStrike(Entity<CrocusLightningComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        var elapsed = _timing.CurTime - ent.Comp.Strike;
        if (elapsed >= ent.Comp.Duration || _active == ent.Owner && _strike == ent.Comp.Strike)
            return;

        _active = ent.Owner;
        _strike = ent.Comp.Strike;
        _started = _timing.AnimationTime - elapsed;
        _ambience.QueueThunder(ent, _started);
    }

    public override void Update(float frameTime)
    {
        if (!_timing.IsFirstTimePredicted || _active is not { } uid)
            return;

        var elapsed = _timing.AnimationTime - _started;
        if (!TryComp<CrocusLightningComponent>(uid, out var flash) || elapsed >= flash.Duration ||
            !TryComp<CrocusCloudComponent>(uid, out var clouds) || !TryComp<CEZMapNetworkComponent>(uid, out var network))
        {
            _active = null;
            return;
        }

        var strength = flash.Flash.A * (1f - (float) (elapsed / flash.Duration));
        foreach (var (level, map) in network.ZLevels)
        {
            if (level >= 0 && level < clouds.Level && TryComp<MapLightComponent>(map, out var light))
                light.AmbientLightColor = Color.InterpolateBetween(light.AmbientLightColor, flash.Flash.WithAlpha(1f), strength);
        }
    }
}
