using System.Numerics;
using Content.Shared._Mono.Grid;
using Robust.Client.Audio;
using Robust.Client.Player;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Audio.Sources;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client.Shuttles;

public sealed partial class ThrusterSystem
{
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;

    private sealed class Bank
    {
        public EntityUid? Stream;
        public SoundSpecifier? Sound;
        public int Count;
        public int PitchSum;
        public float Pitch;
        public float Gain;
        public float Distance;
        public Vector2 Position;
    }

    private Dictionary<EntityUid, byte> _burns = new();
    private Dictionary<EntityUid, Bank> _banks = new();
    private ShipBurnEvent? _crewBurn;
    private TimeSpan _expires;

    public override void Initialize()
    {
        base.Initialize();
        UpdatesOutsidePrediction = true;
        UpdatesBefore.Add(typeof(AudioSystem));
        SubscribeLocalEvent<ThrusterComponent, ComponentShutdown>((uid, _, _) => _burns.Remove(uid));
        SubscribeNetworkEvent<ShipBurnEvent>(OnBurn);
    }

    private void OnBurn(ShipBurnEvent ev)
    {
        _crewBurn = ev.Count > 0 ? ev : null;
        _expires = _timing.CurTime + TimeSpan.FromSeconds(1.5);
    }

    public override void FrameUpdate(float frameTime)
    {
        if (_timing.CurTime >= _expires)
            _crewBurn = null;
        if (_burns.Count == 0 && _banks.Count == 0 && _crewBurn == null)
            return;

        var mix = _prototypes.Index<ShipAudioPrototype>("Default");
        var range = Math.Max(mix.SmallBurn.Params.MaxDistance, Math.Max(mix.MediumBurn.Params.MaxDistance, mix.LargeBurn.Params.MaxDistance));
        var listener = _audio.GetListenerCoordinates();
        var own = TryComp(_player.LocalEntity, out TransformComponent? player) && player.MapID == listener.MapId ? player.GridUid : null;
        foreach (var bank in _banks.Values)
        {
            bank.Count = bank.PitchSum = 0;
            bank.Distance = float.MaxValue;
        }
        foreach (var (uid, pitch) in _burns)
        {
            if (!TryComp(uid, out TransformComponent? xform) || xform.MapID != listener.MapId ||
                xform.GridUid is not { } grid || xform.ParentUid != grid || !xform.Anchored)
                continue;
            var distance = Vector2.DistanceSquared(_transform.GetWorldPosition(xform), listener.Position);
            if (grid != own && distance > range * range)
                continue;
            if (!_banks.TryGetValue(grid, out var bank))
                _banks.Add(grid, bank = new Bank());
            bank.Count++;
            bank.PitchSum += pitch;
            if (distance < bank.Distance)
            {
                bank.Position = xform.LocalPosition;
                bank.Distance = distance;
            }
        }

        if (own is { } ship && _crewBurn is { } burn && GetEntity(burn.Grid) == ship)
        {
            if (!_banks.TryGetValue(ship, out var bank))
                _banks.Add(ship, bank = new Bank());
            bank.Count = burn.Count;
            bank.PitchSum = burn.Pitch * burn.Count;
        }

        foreach (var (grid, bank) in _banks)
        {
            if (!TryComp<MapGridComponent>(grid, out var hull) || TerminatingOrDeleted(grid))
            {
                _audio.Stop(bank.Stream);
                _banks.Remove(grid);
                continue;
            }
            var firing = bank.Count != 0;
            bank.Gain = Math.Clamp(bank.Gain + frameTime * (firing ? 8f : -2.5f), 0f, 1f);
            if (!firing && bank.Gain <= 0f)
            {
                _audio.Stop(bank.Stream);
                _banks.Remove(grid);
                continue;
            }
            if (own == grid)
                bank.Position = Vector2.Transform(listener.Position, _transform.GetInvWorldMatrix(grid));
            var extent = MathF.Max(hull.LocalAABB.Width, hull.LocalAABB.Height);
            bank.Sound ??= extent >= 40f || bank.Count >= 12 ? mix.LargeBurn : extent >= 20f || bank.Count >= 4 ? mix.MediumBurn : mix.SmallBurn;
            var settings = bank.Sound.Params;
            var volume = settings.Volume + (grid == own ? mix.InteriorVolume : 0f) + 20f * MathF.Log10(MathF.Max(0.005f, bank.Gain));
            var pitch = firing ? settings.Pitch * bank.PitchSum * 0.01f / bank.Count : bank.Pitch;
            if (!TryComp<AudioComponent>(bank.Stream, out var audio))
            {
                if (!firing)
                    continue;
                var parameters = settings.WithLoop(true).WithVolume(volume).WithPitchScale(pitch);
                bank.Pitch = pitch;
                bank.Stream = _audio.PlayPvs(bank.Sound, new EntityCoordinates(grid, bank.Position), parameters)?.Entity;
                continue;
            }
            var transform = Transform(bank.Stream.Value);
            if (Vector2.DistanceSquared(transform.LocalPosition, bank.Position) > 0.0025f)
                _transform.SetLocalPosition(bank.Stream.Value, bank.Position, transform);
            _audio.SetVolume(bank.Stream, volume, audio);
            bank.Pitch = MathHelper.Lerp(bank.Pitch, pitch, MathF.Min(1f, frameTime * 6f));
            var source = (IAudioSource) audio;
            if (!MathHelper.CloseTo(source.Pitch, bank.Pitch))
                source.Pitch = bank.Pitch;
        }
    }
}
