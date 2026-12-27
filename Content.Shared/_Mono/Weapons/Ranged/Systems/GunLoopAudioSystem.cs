using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Collections;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Shared._Mono.Weapons.Ranged.Systems;

public sealed partial class GunLoopAudioSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private GunHullAudioSystem _hullAudio = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!;

    private readonly Dictionary<EntityUid, LoopState> _loops = new();

    private sealed class LoopState
    {
        public EntityUid? StartStream;
        public EntityUid? LoopStream;
        public EntityUid? HullLoopStream;
        public TimeSpan LastShot;
        public TimeSpan? LoopBeginAt;
        public bool LoopPlaying;
        public bool Ending;
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<GunComponent, GunShotEvent>(OnGunShot);
        SubscribeLocalEvent<GunComponent, ComponentShutdown>(OnGunShutdown);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var toEnd = new ValueList<EntityUid>();
        var now = _timing.CurTime;

        foreach (var (uid, state) in _loops)
        {
            if (!TryComp<GunComponent>(uid, out var gun))
            {
                toEnd.Add(uid);
                continue;
            }

            if (state.Ending)
                continue;

            var grace = Math.Max(0.01f, gun.SoundLoopGrace);
            var rate = GetFireRate(gun);
            if (gun.SoundLoopFireRate > 0f && rate > 0f)
                grace = Math.Max(grace, 2f / rate + (float) _timing.TickPeriod.TotalSeconds);

            if (now > state.LastShot + TimeSpan.FromSeconds(grace))
            {
                toEnd.Add(uid);
                continue;
            }

            if (state.LoopBeginAt != null && !state.LoopPlaying && now >= state.LoopBeginAt.Value)
            {
                state.LoopBeginAt = null;
                StartLoopLayers(uid, gun, state);
            }
        }

        foreach (var uid in toEnd)
        {
            if (!TryComp<GunComponent>(uid, out var gun))
            {
                ForceCleanup(uid);
                continue;
            }

            EndLoop(uid, gun);
        }
    }

    private void OnGunShutdown(Entity<GunComponent> ent, ref ComponentShutdown args)
    {
        EndLoop(ent.Owner, ent.Comp);
    }

    private void OnGunShot(Entity<GunComponent> ent, ref GunShotEvent args)
    {
        var gun = ent.Comp;
        if (gun.SoundLoop == null)
            return;

        if (_loops.TryGetValue(ent.Owner, out var state))
        {
            if (state.Ending)
                return;

            state.LastShot = _timing.CurTime;
            return;
        }

        state = new LoopState
        {
            LastShot = _timing.CurTime,
        };

        if (gun.SoundStart != null)
        {
            var start = _audio.PlayPvs(gun.SoundStart, ent.Owner);
            state.StartStream = start?.Entity;
            state.LoopBeginAt = _timing.CurTime + GetLength(gun.SoundStart);
            state.LoopPlaying = false;

            if (TryComp<GunHullAudioComponent>(ent.Owner, out var hull) && hull.PlayOnLoopStart)
                _hullAudio.TryPlayHull(ent.Owner, hull, gun.SoundStart, loop: false);
        }
        else
        {
            StartLoopLayers(ent.Owner, gun, state);
        }

        _loops[ent.Owner] = state;

        var startEv = new GunLoopAudioStartedEvent();
        RaiseLocalEvent(ent.Owner, ref startEv);
    }

    private static float GetFireRate(GunComponent gun)
    {
        return gun.SelectedMode == SelectiveFire.Burst || gun.BurstActivated
            ? gun.BurstFireRate
            : gun.FireRateModified;
    }

    private void StartLoopLayers(EntityUid uid, GunComponent gun, LoopState state)
    {
        if (gun.SoundLoop == null)
            return;

        var rate = GetFireRate(gun);
        var speed = gun.SoundLoopFireRate > 0f && rate > 0f ? rate / gun.SoundLoopFireRate : 1f;
        var near = _audio.PlayPvs(gun.SoundLoop, uid, AudioParams.Default.WithLoop(true).WithPitchScale(speed));
        state.LoopStream = near?.Entity;
        state.LoopPlaying = near != null;

        if (TryComp<GunHullAudioComponent>(uid, out var hull) && hull.PlayOnLoopStart)
        {
            var hullSound = hull.Sound ?? gun.SoundLoop;
            state.HullLoopStream = _hullAudio.TryPlayHull(uid, hull, hullSound, loop: true, speed: speed);
        }
    }

    private void EndLoop(EntityUid uid, GunComponent gun)
    {
        if (!_loops.TryGetValue(uid, out var state))
            return;

        if (state.Ending)
            return;

        state.Ending = true;

        if (state.StartStream != null)
        {
            _audio.Stop(state.StartStream);
            state.StartStream = null;
        }

        if (state.LoopStream != null)
        {
            _audio.Stop(state.LoopStream);
            state.LoopStream = null;
        }

        if (state.HullLoopStream != null)
        {
            _audio.Stop(state.HullLoopStream);
            state.HullLoopStream = null;
        }

        state.LoopPlaying = false;
        state.LoopBeginAt = null;

        if (gun.SoundEnd != null)
        {
            _audio.PlayPvs(gun.SoundEnd, uid);

            if (TryComp<GunHullAudioComponent>(uid, out var hull) && hull.PlayOnLoopStart)
                _hullAudio.TryPlayHull(uid, hull, gun.SoundEnd, loop: false);
        }

        _loops.Remove(uid);

        var endEv = new GunLoopAudioStoppedEvent();
        RaiseLocalEvent(uid, ref endEv);
    }

    private void ForceCleanup(EntityUid uid)
    {
        if (!_loops.Remove(uid, out var state))
            return;

        if (state.StartStream != null)
            _audio.Stop(state.StartStream);
        if (state.LoopStream != null)
            _audio.Stop(state.LoopStream);
        if (state.HullLoopStream != null)
            _audio.Stop(state.HullLoopStream);
    }

    private TimeSpan GetLength(SoundSpecifier sound)
    {
        try
        {
            return _audio.GetAudioLength(_audio.ResolveSound(sound));
        }
        catch
        {
            return TimeSpan.FromSeconds(0.05);
        }
    }

    public bool IsLooping(EntityUid uid)
    {
        return _loops.TryGetValue(uid, out var state) && !state.Ending;
    }
}

[ByRefEvent]
public readonly record struct GunLoopAudioStartedEvent;

[ByRefEvent]
public readonly record struct GunLoopAudioStoppedEvent;
