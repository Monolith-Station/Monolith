using System.Numerics;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Robust.Client.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Audio.Sources;

namespace Content.Client._Mono.Weapons.Ranged.Systems;

public sealed partial class GunHullAudioClientSystem : EntitySystem
{
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private SharedTransformSystem _xform = default!;

    public override void Initialize()
    {
        base.Initialize();

        UpdatesOutsidePrediction = true;
        UpdatesBefore.Add(typeof(AudioSystem));
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        var listener = _audio.GetListenerCoordinates();
        var query = EntityQueryEnumerator<AudioComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var audio, out var xform))
        {
            var hullStream = HasComp<GunHullAudioStreamComponent>(uid);
            if (audio.Started && !hullStream)
                continue;

            if (xform.MapID != listener.MapId || !TryComp<GunHullAudioComponent>(xform.ParentUid, out var hull))
                continue;

            var position = _xform.GetWorldPosition(xform);
            if (!audio.Started)
                audio.Position = position;

            if (!hullStream || hull.PitchPerMeter == 0f)
                continue;

            var distance = Vector2.Distance(listener.Position, position);
            var pitch = MathF.Max(hull.MinPitchScale, hull.PitchScale + distance * hull.PitchPerMeter);

            // ignore the idiot warning
            var source = (IAudioSource) audio;
            if (!MathHelper.CloseTo(source.Pitch, pitch))
                source.Pitch = pitch;
        }
    }
}
