using System.Numerics;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Robust.Client.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Audio.Sources;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;

namespace Content.Client._Mono.Weapons.Ranged.Systems;

public sealed partial class GunHullAudioClientSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private ISharedPlayerManager _players = default!;
    [Dependency] private SharedTransformSystem _xform = default!;

    public override void Initialize()
    {
        base.Initialize();

        UpdatesOutsidePrediction = true;
        UpdatesAfter.Add(typeof(AudioSystem)); // either we have it overwritten by the wall/fixture occlusion or we have it overwritten to 0 by the flag
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        if (_players.LocalEntity is not { } listener)
            return;

        var listenerPos = _xform.GetWorldPosition(listener);

        var query = EntityQueryEnumerator<GunHullAudioStreamComponent, AudioComponent>();
        while (query.MoveNext(out var audioUid, out var stream, out var audio))
        {
            if (!stream.Source.IsValid() || Deleted(stream.Source))
                continue;

            var sourcePos = _xform.GetWorldPosition(stream.Source);
            var dist = Vector2.Distance(listenerPos, sourcePos);

            var occlusion = Math.Clamp(
                stream.BaseOcclusion + dist * stream.OcclusionPerMeter,
                stream.BaseOcclusion,
                stream.MaxOcclusion);

            var volume = stream.BaseVolume + dist * stream.VolumePerMeter;
            if (volume < stream.MinVolume)
                volume = stream.MinVolume;

            var pitch = stream.BasePitch + dist * stream.PitchPerMeter;
            if (pitch < stream.MinPitch)
                pitch = stream.MinPitch;

            if (!MathHelper.CloseTo(audio.Params.Volume, volume))
                _audio.SetVolume(audioUid, volume, audio);

            // ignore the idiot warning
            var source = (IAudioSource) audio;
            if (!MathHelper.CloseTo(source.Pitch, pitch))
                source.Pitch = pitch;

            if (!MathHelper.CloseTo(audio.Occlusion, occlusion))
                audio.Occlusion = occlusion;
        }
    }
}
