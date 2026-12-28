using System.Numerics;
using Content.Client.GameTicking.Managers;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._Mono.Crocus;
using Content.Shared.CCVar;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Physics;
using Content.Shared.Weather;
using Robust.Client.Player;
using Robust.Client.Timing;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Client._Mono.Crocus;

public sealed partial class CrocusAmbienceSystem : EntitySystem
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IClientGameTiming _timing = default!;
    [Dependency] private ClientGameTicker _ticker = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedWeatherSystem _weather = default!;
    [Dependency] private CESharedZLevelsSystem _levels = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private EntityQuery<PhysicsComponent> _bodies = default!;

    private HashSet<EntityUid> _networks = new();
    private CrocusAmbiencePrototype _settings = default!;
    private EntityUid? _network;
    private EntityUid? _map;
    private EntityUid? _grid;
    private Vector2i _tile;
    private bool _checkPosition;
    private TimeSpan _recheckAt;

    private static Vector2i[] Neighbors = [Vector2i.Up, Vector2i.Right, Vector2i.Down, Vector2i.Left];
    private Queue<(Vector2i Tile, int Distance)> _frontier = new();
    private HashSet<Vector2i> _visited = new();

    private Loop[] _loops = [];
    private SoundSpecifier? _target;
    private float _volume;
    private float _targetExposure;
    private float _exposure;
    private bool _mixing;
    private TimeSpan _nextShot;
    private EntityUid? _shot;
    private float _shotGain;
    private int _depth;
    private TimeSpan? _thunderAt;
    private SoundSpecifier? _thunderSound;
    private EntityUid? _thunder;
    private float _thunderGain;

    private float AmbienceGain => _volume * _settings.Gain * _exposure;

    public override void Initialize()
    {
        base.Initialize();
        UpdatesOutsidePrediction = true;
        Subs.CVar(_config, CCVars.AmbienceVolume, OnVolume, true);
        SubscribeLocalEvent<CrocusCloudComponent, ComponentStartup>(OnClouds);
        SubscribeLocalEvent<CrocusCloudComponent, ComponentShutdown>(OnCloudsRemoved);
        SubscribeLocalEvent<LocalPlayerAttachedEvent>(_ => _recheckAt = TimeSpan.Zero);
        SubscribeLocalEvent<LocalPlayerDetachedEvent>(_ => StopAll());
        SubscribeLocalEvent<ActorComponent, MoveEvent>(OnMove);
    }

    public override void Shutdown()
    {
        StopAll();
        base.Shutdown();
    }

    private void OnClouds(Entity<CrocusCloudComponent> ent, ref ComponentStartup args)
    {
        if (_networks.Count == 0)
        {
            if (!ProtoMan.TryIndex(CrocusAmbiencePrototype.Settings, out var settings) || settings.FadeDistance <= 0)
                return;

            _settings = settings;
            _loops = [new(settings.Forest), new(settings.NightForest), new(settings.Winter), new(settings.Wind), new(settings.Tunnel)];
            var capacity = 1 + 2 * settings.FadeDistance * (settings.FadeDistance - 1);
            _frontier.EnsureCapacity(capacity);
            _visited.EnsureCapacity(capacity);
        }

        _networks.Add(ent.Owner);
        _recheckAt = TimeSpan.Zero;
    }

    private void OnCloudsRemoved(Entity<CrocusCloudComponent> ent, ref ComponentShutdown args)
    {
        _networks.Remove(ent.Owner);
        if (_network == ent.Owner)
            StopAll();
    }

    internal void QueueThunder(Entity<CrocusLightningComponent> ent, TimeSpan started)
    {
        if (_network != ent.Owner || _depth < 0 || _settings.ThunderSpeed <= 0f ||
            !TryComp<CrocusCloudComponent>(ent.Owner, out var deck) || _depth >= deck.Level)
            return;

        var flash = ent.Comp;
        var distance = Vector2.Distance(_tile + new Vector2(0.5f), flash.Position);
        _thunderSound = _depth == flash.Level && distance <= _settings.CloseThunderRange
            ? _settings.CloseThunder
            : _settings.FarThunder;
        _thunderAt = started + TimeSpan.FromSeconds(distance / _settings.ThunderSpeed);
    }

    private void OnVolume(float volume)
    {
        _volume = volume;
        if (volume <= 0f)
            StopAll();
        else
            _mixing = true;
    }

    private void OnMove(Entity<ActorComponent> ent, ref MoveEvent args)
    {
        if (_networks.Count == 0 || _checkPosition || args.OnlyRotation || ent.Owner != _player.LocalEntity)
            return;

        _checkPosition = _network != null || args.ParentChanged;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_networks.Count == 0 || _volume <= 0f || !_timing.IsFirstTimePredicted || _player.LocalEntity is not { } listener)
            return;

        var now = _timing.CurTime;
        if ((_checkPosition || now >= _recheckAt) && !TryRefresh(listener, now))
        {
            StopAll();
            _checkPosition = false;
            _recheckAt = now + _settings.RecheckInterval;
            return;
        }

        if (_network == null)
            return;

        if (_mixing)
            Mix(frameTime);

        if (now >= _nextShot)
            TryGunfire(now);

        if (_timing.AnimationTime >= _thunderAt && _thunderSound is { } sound)
        {
            _thunderAt = null;
            if (_exposure <= 0f || _targetExposure <= 0f)
                return;

            _audio.Stop(_thunder);
            _thunderGain = SharedAudioSystem.VolumeToGain(sound.Params.Volume);
            _thunder = Play(sound, false, AmbienceGain * _thunderGain);
        }
    }

    private bool TryRefresh(EntityUid listener, TimeSpan now)
    {
        if (!TryComp(listener, out TransformComponent? xform) || xform.MapUid is not { } map ||
            !TryComp<MapGridComponent>(xform.GridUid ?? map, out var grid))
            return false;

        var gridId = xform.GridUid ?? map;
        var tile = _maps.LocalToTile(gridId, grid, xform.Coordinates);
        _checkPosition = false;
        if (_grid == gridId && _map == map && _tile == tile && now < _recheckAt)
            return true;

        var levelMap = CompOrNull<CEZTransitMapComponent>(map)?.LowerMap ?? map;
        if (!TryComp<CEZMapComponent>(levelMap, out var level) || !_networks.Contains(level.NetworkUid) ||
            !HasComp<CEZMapNetworkComponent>(level.NetworkUid))
            return false;

        if (_network != level.NetworkUid)
        {
            StopAll();
            _network = level.NetworkUid;
            ScheduleGunfire(now);
        }

        _grid = gridId;
        _map = map;
        _tile = tile;
        _depth = level.Depth;
        _recheckAt = now + _settings.RecheckInterval;
        var sound = GetSound(levelMap, level.Depth, now);
        var exposure = level.Depth < 0 ? 1f : GetExposure((gridId, grid), tile);
        if (level.Depth < 0 && _shot != null)
            _shot = _audio.Stop(_shot);
        if ((_thunderAt != null || _thunder != null) &&
            (_depth < 0 || _depth >= Comp<CrocusCloudComponent>(level.NetworkUid).Level))
            StopThunder();
        _mixing |= _target != sound || _targetExposure != exposure;
        _target = sound;
        _targetExposure = exposure;
        return true;
    }

    private SoundSpecifier GetSound(EntityUid map, int depth, TimeSpan now)
    {
        if (depth < 0)
            return _settings.Tunnel;
        if (depth >= _settings.WindLevel)
            return _settings.Wind;
        if (HasComp<CrocusWinterComponent>(map))
            return _settings.Winter;
        if (!TryComp<LightCycleComponent>(map, out var cycle) || !cycle.Enabled)
            return _settings.Forest;

        var time = (float) (now - _ticker.RoundStartTimeSpan + cycle.Offset).TotalSeconds;
        return SharedLightCycleSystem.CalculateLightLevel(cycle, time) < _settings.NightLightThreshold
            ? _settings.NightForest
            : _settings.Forest;
    }

    internal float? GetWeatherGain(EntityUid map)
    {
        if (_map != map)
            return null;

        return _depth < 0 ? 0f : AmbienceGain;
    }

    private float GetExposure(Entity<MapGridComponent> grid, Vector2i origin)
    {
        if (HasComp<ImplicitRoofComponent>(grid.Owner))
            return 0f;

        TryComp<RoofComponent>(grid.Owner, out var roof);
        _frontier.Clear();
        _visited.Clear();
        _visited.Add(origin);
        _frontier.Enqueue((origin, 0));
        while (_frontier.TryDequeue(out var node))
        {
            if (node.Distance > 0 && IsBlocked(grid, node.Tile))
                continue;

            var tile = _maps.GetTileRef(grid, node.Tile);
            var exposed = tile.Tile.IsEmpty
                ? HasOpenSky(grid.Owner, node.Tile)
                : _weather.CanWeatherAffect(grid.Owner, grid.Comp, tile, roof);
            if (exposed)
                return 1f - node.Distance / (float) _settings.FadeDistance;

            if (node.Distance + 1 >= _settings.FadeDistance)
                continue;

            foreach (var offset in Neighbors)
            {
                var next = node.Tile + offset;
                if (_visited.Add(next))
                    _frontier.Enqueue((next, node.Distance + 1));
            }
        }

        return 0f;
    }

    private bool IsBlocked(Entity<MapGridComponent> grid, Vector2i tile)
    {
        foreach (var uid in _maps.GetAnchoredEntities(grid, tile))
        {
            if (_bodies.TryComp(uid, out var body) && body.CanCollide && body.Hard &&
                (body.CollisionLayer & (int) (CollisionGroup.Impassable | CollisionGroup.InteractImpassable)) != 0)
                return true;
        }

        return false;
    }

    private bool HasOpenSky(EntityUid map, Vector2i tile)
    {
        while (_levels.TryMapUp(map, out var above))
        {
            if (!TryComp<MapGridComponent>(above.Owner, out var grid) ||
                !CEZLevelOpeningCache.IsOpeningTile((above.Owner, grid), tile, _maps, _tiles))
                return false;

            map = above.Owner;
        }

        return true;
    }

    private void Mix(float frameTime)
    {
        var previous = _exposure;
        _exposure = Fade(previous, _targetExposure, frameTime, _settings.ExposureFadeTime);
        _mixing = _exposure != _targetExposure;
        var gain = AmbienceGain;
        foreach (var loop in _loops)
        {
            var target = loop.Sound == _target ? 1f : 0f;
            if (target == 0f && loop.Weight == 0f)
                continue;

            var starting = previous == 0f || loop.Weight == 0f;
            loop.Weight = previous == 0f ? target : Fade(loop.Weight, target, frameTime, _settings.CrossfadeTime);
            _mixing |= loop.Weight != target;
            var level = gain * loop.Weight * loop.Gain;
            if (level <= 0f)
                loop.Stream = _audio.Stop(loop.Stream);
            else if (starting)
                loop.Stream = Play(loop.Sound, true, level);
            else if (TryComp<AudioComponent>(loop.Stream, out var audio))
                _audio.SetGain(loop.Stream, level, audio);
        }

        MixCue(ref _shot, gain * _shotGain);
        MixCue(ref _thunder, gain * _thunderGain);
    }

    private void MixCue(ref EntityUid? stream, float gain)
    {
        if (!TryComp<AudioComponent>(stream, out var audio))
            stream = null;
        else if (gain <= 0f)
            stream = _audio.Stop(stream, audio);
        else
            _audio.SetGain(stream, gain, audio);
    }

    private static float Fade(float current, float target, float frameTime, float duration)
    {
        var step = duration > 0f ? frameTime / duration : 1f;
        return Math.Clamp(target, current - step, current + step);
    }

    private EntityUid? Play(SoundSpecifier sound, bool loop, float gain)
    {
        var parameters = sound.Params.WithLoop(loop).WithVolume(SharedAudioSystem.GainToVolume(gain));
        return _audio.PlayGlobal(sound, Filter.Local(), false, parameters)?.Entity;
    }

    private void ScheduleGunfire(TimeSpan now)
    {
        var interval = _settings.GunfireInterval;
        _nextShot = _settings.Gunfire.Count == 0 || interval.Min <= 0 || interval.Max < interval.Min
            ? TimeSpan.MaxValue
            : now + TimeSpan.FromSeconds(interval.Next(_random));
    }

    private void TryGunfire(TimeSpan now)
    {
        ScheduleGunfire(now);
        if (_target == _settings.Tunnel || _targetExposure <= 0f || _exposure <= 0f || Exists(_shot))
            return;

        var sound = _random.Pick(_settings.Gunfire);
        _shotGain = SharedAudioSystem.VolumeToGain(sound.Params.Volume);
        _shot = Play(sound, false, AmbienceGain * _shotGain);
    }

    private void StopThunder()
    {
        _thunderAt = null;
        _thunderSound = null;
        _thunder = _audio.Stop(_thunder);
    }

    private void StopAll()
    {
        _recheckAt = TimeSpan.Zero;
        if (_network == null)
            return;

        _network = _map = _grid = null;
        _target = null;
        _exposure = _targetExposure = 0f;
        _mixing = false;
        StopThunder();
        _shot = _audio.Stop(_shot);
        foreach (var loop in _loops)
        {
            loop.Stream = _audio.Stop(loop.Stream);
            loop.Weight = 0f;
        }
    }

    private sealed class Loop(SoundSpecifier sound)
    {
        public SoundSpecifier Sound = sound;
        public float Gain = SharedAudioSystem.VolumeToGain(sound.Params.Volume);
        public float Weight;
        public EntityUid? Stream;
    }
}
