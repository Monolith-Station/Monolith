using System.Numerics;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Robust.Client.Audio;
using Robust.Shared;
using Robust.Shared.Audio.Components;
using Robust.Shared.Audio.Sources;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;

namespace Content.Client._Mono.Weapons.Ranged.Systems;

public sealed partial class GunHullAudioClientSystem : EntitySystem
{
    [Dependency] private readonly AudioSystem _audio = default!;
    [Dependency] private readonly IConfigurationManager _cfg = default!;
    [Dependency] private readonly SharedPhysicsSystem _physics = default!;
    [Dependency] private readonly ISharedPlayerManager _players = default!;
    [Dependency] private readonly SharedTransformSystem _xform = default!;

    public override void Initialize()
    {
        base.Initialize();

        UpdatesOutsidePrediction = true;
        UpdatesAfter.Add(typeof(AudioSystem));

        _audio.GetOcclusionOverride += GetOcclusion;
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _audio.GetOcclusionOverride -= GetOcclusion;
    }

    private float GetOcclusion(MapCoordinates listener, Vector2 delta, float distance, EntityUid? ignoredEnt)
    {
        // PlayEntity parents the audio entity to the gun, so ignoredEnt is the gun.
        if (ignoredEnt is { } gunUid &&
            TryComp<GunHullAudioComponent>(gunUid, out var hull))
        {
            return Math.Clamp(
                hull.Occlusion + distance * hull.OcclusionPerMeter,
                hull.Occlusion,
                hull.MaxOcclusion);
        }

        // Fallback: mirror RobustToolbox's default occlusion raycast so non-hull
        // audio keeps its normal wall occlusion.
        if (distance <= 0.1f)
            return 0f;

        var rayLength = MathF.Min(distance, _cfg.GetCVar(CVars.AudioRaycastLength));
        var ray = new CollisionRay(listener.Position, delta / distance, _audio.OcclusionCollisionMask);
        return _physics.IntersectRayPenetration(listener.MapId, ray, rayLength, ignoredEnt);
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
        }
    }
}
