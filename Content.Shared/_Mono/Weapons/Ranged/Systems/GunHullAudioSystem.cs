using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Shared._Mono.Weapons.Ranged.Systems;

public sealed partial class GunHullAudioSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private GunLoopAudioSystem _loopAudio = default!;
    [Dependency] private ISharedPlayerManager _players = default!;
    [Dependency] private INetManager _net = default!;

    private const int MaxHullPerTick = 32;
    private int _hullPlays;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<GunHullAudioComponent, GunShotEvent>(OnGunShot);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        _hullPlays = 0;
    }

    private void OnGunShot(Entity<GunHullAudioComponent> ent, ref GunShotEvent args)
    {
        var looping = _loopAudio.IsLooping(ent.Owner);

        if (looping && !ent.Comp.AlsoPlayWhileLooping)
            return;

        if (!ent.Comp.PlayOnShot)
            return;

        if (_hullPlays >= MaxHullPerTick)
            return;

        if (Transform(ent.Owner).GridUid is not { })
            return;

        if (!TryComp<GunComponent>(ent.Owner, out var gun))
            return;

        var sound = ent.Comp.Sound
                    ?? (looping ? gun.SoundLoop : null)
                    ?? gun.SoundGunshotModified
                    ?? gun.SoundGunshot;

        if (sound == null)
            return;

        if (TryPlayHull(ent.Owner, ent.Comp, sound, loop: false) != null)
            _hullPlays++;
    }

    public EntityUid? TryPlayHull(EntityUid gunUid, GunHullAudioComponent hull, SoundSpecifier sound, bool loop, float speed = 1f)
    {
        if (Transform(gunUid).GridUid is not { } gridUid)
            return null;

        var filter = Filter.Empty();
        foreach (var session in _players.Sessions)
        {
            if (session.AttachedEntity is not { } listener)
                continue;

            if (Transform(listener).GridUid == gridUid)
                filter.AddPlayer(session);
        }

        if (filter.Count == 0)
            return null;

        var parameters = BuildHullParams(hull, loop, speed);
        var played = _audio.PlayEntity(sound, filter, gunUid, !_net.IsClient, parameters);
        if (played == null)
            return null;

        AddComp<GunHullAudioStreamComponent>(played.Value.Entity);
        return played.Value.Entity;
    }

    public static AudioParams BuildHullParams(GunHullAudioComponent hull, bool loop, float speed = 1f)
    {
        return AudioParams.Default
            .WithVolume(hull.Volume)
            .WithMaxDistance(hull.MaxDistance)
            .WithRolloffFactor(hull.RolloffFactor)
            .WithPitchScale(hull.PitchScale * speed)
            .WithLoop(loop);
    }
}
