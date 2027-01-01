using Content.Server._Mono.Crocus;
using Content.Server.Weather;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Weather;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class DistrictWeatherComponent : Component
{
    public DistrictRaidDunGen Settings = default!;

    [AutoPausedField]
    public TimeSpan Next;

    public DistrictStackComponent? Stack;
    public bool Winter;
    public Box2i StrikeArea;

    [AutoPausedField]
    public TimeSpan? ClearAt;

    [AutoPausedField]
    public TimeSpan? NextStrike;
}

public sealed partial class DistrictWeatherSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private WeatherSystem _weather = default!;
    [Dependency] private CrocusClimateSystem _climate = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private TimeSpan _check;

    public void Schedule(EntityUid map, DistrictRaidDunGen settings, bool winter)
    {
        if (settings.Weather.Count == 0 || HasComp<DistrictWeatherComponent>(map) ||
            settings.DrySeconds.X <= 0 || settings.DrySeconds.Y < settings.DrySeconds.X ||
            settings.RainSeconds.X <= 0 || settings.RainSeconds.Y < settings.RainSeconds.X)
            return;

        var schedule = AddComp<DistrictWeatherComponent>(map);
        schedule.Settings = settings;
        schedule.Winter = winter;
        var start = _timing.CurTime - _meta.GetPauseTime(map);
        schedule.Next = start + Delay(settings.DrySeconds) * _random.NextFloat();
    }

    internal void StartFronts(EntityUid map, DistrictStackComponent stack, DistrictChart chart)
    {
        var network = Comp<CEZMapNetworkComponent>(stack.Network);
        _climate.SetDistrictFront(stack.Climate, (stack.Network, network), null, null);
        if (!TryComp<DistrictWeatherComponent>(map, out var schedule))
            return;
        schedule.Stack = stack;
        var extent = new Vector2i(chart.Radius, chart.Radius);
        schedule.StrikeArea = new Box2i(chart.Origin - extent, chart.Origin + extent);
    }

    private TimeSpan Delay(Vector2i seconds) => TimeSpan.FromSeconds(_random.Next(seconds.X, seconds.Y + 1));

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        if (now < _check)
            return;
        _check = now + TimeSpan.FromSeconds(1);

        var maps = EntityQueryEnumerator<DistrictWeatherComponent>();
        while (maps.MoveNext(out var map, out var schedule))
        {
            var stack = schedule.Stack;
            if (stack != null && schedule.ClearAt != null)
            {
                var climate = stack.Climate;
                var network = Comp<CEZMapNetworkComponent>(stack.Network);
                if (schedule.ClearAt <= now)
                {
                    _climate.SetDistrictFront(climate, (stack.Network, network), null, null);
                    schedule.ClearAt = null;
                    schedule.NextStrike = null;
                }
                else if (schedule.NextStrike <= now)
                {
                    _climate.Strike(climate, (stack.Network, network), schedule.StrikeArea);
                    schedule.NextStrike = now + TimeSpan.FromSeconds(climate.FlashInterval.Next(_random));
                }
            }

            if (schedule.Next > now || TryComp<WeatherComponent>(map, out var weather) && weather.Weather.Count > 0)
                continue;

            var settings = schedule.Settings;
            var end = now + Delay(settings.RainSeconds);
            schedule.Next = end + Delay(settings.DrySeconds);
            var rain = _random.Pick(settings.Weather);
            if (stack == null)
            {
                _weather.SetWeather(Transform(map).MapID, _prototypes.Index(rain), end);
                continue;
            }
            schedule.ClearAt = end;
            if (_climate.SetDistrictFront(stack.Climate, (stack.Network, Comp<CEZMapNetworkComponent>(stack.Network)), rain, end, schedule.Winter))
                schedule.NextStrike = now + TimeSpan.FromSeconds(stack.Climate.FlashInterval.Next(_random));
        }
    }
}
