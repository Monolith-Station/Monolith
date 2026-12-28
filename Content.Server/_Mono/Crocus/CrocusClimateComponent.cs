using Content.Shared.Destructible.Thresholds;
using Content.Shared.Weather;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Crocus;

[RegisterComponent]
public sealed partial class CrocusClimateComponent : Component
{
    [DataField(required: true)] public TimeSpan VoteDuration;
    [DataField(required: true)] public TimeSpan DayDuration;
    [DataField(required: true)] public TimeSpan DayOffset;
    [DataField(required: true)] public TimeSpan NightDuration;
    [DataField(required: true)] public TimeSpan NightOffset;
    [DataField(required: true)] public float MinimumLight;
    [DataField(required: true)] public Color MinimumColor;

    [DataField(required: true)] public float WinterChance;
    [DataField(required: true)] public int CloudLevel;
    [DataField(required: true)] public Dictionary<string, float> Weights = new();
    [DataField(required: true)] public Dictionary<string, CrocusForecast> Forecasts = new();
    [DataField(required: true)] public Dictionary<string, CrocusFront> Fronts = new();

    [DataField(required: true)] public MinMax FlashInterval;
    [DataField(required: true)] public TimeSpan FlashDuration;
    [DataField(required: true)] public Color FlashColor;
    [DataField(required: true)] public MinMax ThunderDelay;
    [DataField(required: true)] public SoundSpecifier Thunder = default!;

    public EntityUid? Network;
    public bool Winter;
    public CrocusForecast? Forecast;
    public int Phase;
    public TimeSpan? NextFront;
    public TimeSpan? NextThunder;
}

[DataDefinition]
public sealed partial class CrocusForecast
{
    [DataField(required: true)] public List<string> Sequence = new();
    [DataField] public MinMax Duration;
}

[DataDefinition]
public sealed partial class CrocusFront
{
    [DataField] public ProtoId<WeatherPrototype>? Rain;
    [DataField] public ProtoId<WeatherPrototype>? Snow;
    [DataField(required: true)] public Color Ambient;
    [DataField(required: true)] public Color CloudColor;
    [DataField(required: true)] public float CloudCover;
    [DataField(required: true)] public float CloudShadow;
    [DataField] public bool Lightning;
}
