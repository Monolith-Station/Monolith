using Content.Server._CE.ZLevels.Core;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Rules;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._Mono.Crocus;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Random.Helpers;
using Content.Shared.Weather;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Map.Events;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._Mono.Crocus;

public readonly record struct CrocusSeasonEvent(EntityUid Map, bool Winter);

public sealed partial class CrocusClimateSystem : GameRuleSystem<CrocusClimateComponent>
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private CEZLevelsSystem _levels = default!;
    [Dependency] private SharedWeatherSystem _weather = default!;
    [Dependency] private SharedLightCycleSystem _lights = default!;
    [Dependency] private SharedAudioSystem _audio = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<BeforeEntityReadEvent>(OnBeforeEntityRead);
        SubscribeLocalEvent<RoundStartedEvent>(OnRoundStarted);
    }

    protected override void Added(EntityUid uid, CrocusClimateComponent climate, GameRuleComponent rule, GameRuleAddedEvent args)
    {
        climate.Winter = RobustRandom.Prob(climate.WinterChance);
    }

    private void OnBeforeEntityRead(BeforeEntityReadEvent args)
    {
        if (GameTicker.RunLevel != GameRunLevel.PreRoundLobby || GameTicker.CurrentPreset?.ID != "MonoCrocus")
            return;

        var rules = QueryAllRules();
        while (rules.MoveNext(out var uid, out var climate, out var rule))
        {
            if (!climate.Winter || !GameTicker.IsGameRuleAdded(uid, rule))
                continue;

            foreach (var (tree, snowy) in _prototypes.Index(CrocusWinterPrototype.Settings).SnowTrees)
                args.RenamedPrototypes.TryAdd(tree.Id, snowy.Id);
            return;
        }
    }

    private void OnRoundStarted(RoundStartedEvent args)
    {
        var rules = QueryActiveRules();
        if (GameTicker.CurrentPreset?.ID != "MonoCrocus" || !rules.MoveNext(out _, out var climate, out _) ||
            !_maps.TryGetMap(GameTicker.DefaultMap, out var main) || !_levels.TryGetMapNetwork(main.Value, out var network))
            return;

        var day = GameTicker.ResolveCrocusDay();
        ChatManager.DispatchServerAnnouncement(Loc.GetString(day ? "crocus-climate-sunrise" : "crocus-climate-sunset"));

        climate.Network = network.Owner;
        climate.Forecast = climate.Forecasts[RobustRandom.Pick(climate.Weights)];
        climate.Phase = RobustRandom.Next(climate.Forecast.Sequence.Count);
        foreach (var map in network.Comp.ZLevels.Values)
        {
            if (map is not { } mapUid || TerminatingOrDeleted(mapUid))
                continue;

            RaiseLocalEvent(new CrocusSeasonEvent(mapUid, climate.Winter));
            var cycle = EnsureComp<LightCycleComponent>(mapUid);
            cycle.Duration = day ? climate.DayDuration : climate.NightDuration;
            cycle.MinLightLevel = climate.MinimumLight;
            cycle.MinLevel = climate.MinimumColor;
            if (TryComp<SunShadowCycleComponent>(mapUid, out var shadows))
                shadows.Duration = cycle.Duration;
            _lights.SetOffset((mapUid, cycle), day ? climate.DayOffset : climate.NightOffset);
        }

        ApplyFront(climate, network);
    }

    private void ApplyFront(CrocusClimateComponent climate, Entity<CEZMapNetworkComponent> network)
    {
        var forecast = climate.Forecast!;
        var front = climate.Fronts[forecast.Sequence[climate.Phase]];
        SetWeather(climate, network, front);

        if (forecast.Sequence.Count > 1)
        {
            climate.Phase = (climate.Phase + 1) % forecast.Sequence.Count;
            climate.NextFront = Timing.CurTime + TimeSpan.FromSeconds(forecast.Duration.Next(RobustRandom));
        }

        if (front.Lightning && !climate.Winter)
            ScheduleFlash(climate, network.Owner);
        else
        {
            RemComp<CrocusLightningComponent>(network.Owner);
            climate.NextThunder = null;
        }
    }

    private void SetWeather(CrocusClimateComponent climate, Entity<CEZMapNetworkComponent> network, CrocusFront? front)
    {
        var weather = climate.Winter ? front?.Snow : front?.Rain;
        var precipitation = weather is { } id ? _prototypes.Index(id) : null;
        foreach (var (level, map) in network.Comp.ZLevels)
        {
            if (level >= climate.CloudLevel || !TryComp<MapComponent>(map, out var mapComp) || TerminatingOrDeleted(map.Value))
                continue;

            _weather.SetWeather(mapComp.MapId, precipitation, null);
            if (front == null || !TryComp<LightCycleComponent>(map, out var cycle) || cycle.OriginalColor == front.Ambient)
                continue;

            cycle.OriginalColor = front.Ambient;
            Dirty(map.Value, cycle);
        }

        var hasDeck = _levels.TryGetMapAtDepth((network.Owner, network.Comp), climate.CloudLevel, out var deck) &&
                      !TerminatingOrDeleted(deck);
        if (front == null || !hasDeck)
        {
            RemComp<CrocusCloudComponent>(network.Owner);
            if (hasDeck)
                RemComp<CEZCloudLayerComponent>(deck);
            return;
        }

        var layer = EnsureComp<CEZCloudLayerComponent>(deck);
        if (layer.CloudColor != front.CloudColor)
        {
            layer.CloudColor = front.CloudColor;
            Dirty(deck, layer);
        }

        var clouds = EnsureComp<CrocusCloudComponent>(network.Owner);
        clouds.Level = climate.CloudLevel;
        clouds.Cover = Math.Clamp(front.CloudCover, 0f, 1f);
        clouds.Shadow = Math.Clamp(front.CloudShadow, 0f, 1f);
        clouds.ChangedAt = Timing.CurTime;
        Dirty(network.Owner, clouds);
    }

    private void ScheduleFlash(CrocusClimateComponent climate, EntityUid network)
    {
        var strike = Timing.CurTime + TimeSpan.FromSeconds(climate.FlashInterval.Next(RobustRandom));
        var thunder = strike + TimeSpan.FromSeconds(climate.ThunderDelay.Next(RobustRandom));
        if (thunder >= climate.NextFront)
        {
            climate.NextThunder = null;
            return;
        }

        var flash = EnsureComp<CrocusLightningComponent>(network);
        flash.Strike = strike;
        flash.Duration = climate.FlashDuration;
        flash.Flash = climate.FlashColor;
        Dirty(network, flash);
        climate.NextThunder = thunder;
    }

    protected override void ActiveTick(EntityUid uid, CrocusClimateComponent climate, GameRuleComponent rule, float frameTime)
    {
        var now = Timing.CurTime;
        if (climate.NextFront <= now && TryComp<CEZMapNetworkComponent>(climate.Network, out var network))
            ApplyFront(climate, (climate.Network.Value, network));

        if (climate.NextThunder <= now && TryComp<CEZMapNetworkComponent>(climate.Network, out var region))
        {
            PlayThunder(climate, region);
            ScheduleFlash(climate, climate.Network.Value);
        }
    }

    private void PlayThunder(CrocusClimateComponent climate, CEZMapNetworkComponent region)
    {
        var levels = region.ZLevelByEntity;
        var listeners = Filter.Empty().AddWhereAttachedEntity(player =>
            Transform(player).MapUid is { } map && levels.TryGetValue(map, out var level) && level < climate.CloudLevel);
        _audio.PlayGlobal(climate.Thunder, listeners, false);
    }

    protected override void Ended(EntityUid uid, CrocusClimateComponent climate, GameRuleComponent rule, GameRuleEndedEvent args)
    {
        if (!TryComp<CEZMapNetworkComponent>(climate.Network, out var network))
            return;

        RemComp<CrocusLightningComponent>(climate.Network.Value);
        SetWeather(climate, (climate.Network.Value, network), null);
    }
}
