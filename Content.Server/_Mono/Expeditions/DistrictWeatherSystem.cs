using Content.Server.Weather;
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
}

public sealed partial class DistrictWeatherSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private WeatherSystem _weather = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private TimeSpan _check;

    public void Schedule(EntityUid map, DistrictRaidDunGen settings)
    {
        if (settings.Weather.Count == 0 || HasComp<DistrictWeatherComponent>(map) ||
            settings.DrySeconds.X <= 0 || settings.DrySeconds.Y < settings.DrySeconds.X ||
            settings.RainSeconds.X <= 0 || settings.RainSeconds.Y < settings.RainSeconds.X)
            return;

        var schedule = AddComp<DistrictWeatherComponent>(map);
        schedule.Settings = settings;
        var start = _timing.CurTime - _meta.GetPauseTime(map);
        schedule.Next = start + Delay(settings.DrySeconds) * _random.NextFloat();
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
            if (schedule.Next > now || TryComp<WeatherComponent>(map, out var weather) && weather.Weather.Count > 0)
                continue;

            var settings = schedule.Settings;
            var end = now + Delay(settings.RainSeconds);
            schedule.Next = end + Delay(settings.DrySeconds);
            _weather.SetWeather(Transform(map).MapID, _prototypes.Index(_random.Pick(settings.Weather)), end);
        }
    }
}
