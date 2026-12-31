using Content.Shared._Mono.Power;
using Robust.Client.Audio;
using Robust.Client.GameObjects;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Audio.Sources;

namespace Content.Client._Mono.Power;

[RegisterComponent]
public sealed partial class PlasmaTurbineVisualsComponent : Component
{
    [DataField(required: true)] public SoundSpecifier RunningSound = default!;
    [DataField(required: true)] public float MinPitch;
    [DataField(required: true)] public float MaxPitch;
    [DataField(required: true)] public float PitchResponse;

    /// <summary>Fraction of maximum rotor speed where the loop reaches full volume.</summary>
    [DataField(required: true)] public float FadeSpeed;

    public EntityUid? Stream;
    public float Speed;
    public float AudibleSpeed;
}

public sealed partial class PlasmaTurbineVisualsSystem : EntitySystem
{
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private AudioSystem _audio = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<PlasmaTurbineVisualsComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<PlasmaTurbineVisualsComponent, AppearanceChangeEvent>(OnAppearance);
        SubscribeLocalEvent<PlasmaTurbineVisualsComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnInit(Entity<PlasmaTurbineVisualsComponent> ent, ref ComponentInit args)
    {
        if (TryComp<SpriteComponent>(ent, out var sprite))
            _sprite.LayerSetDirOffset((ent.Owner, sprite), "inlet", SpriteComponent.DirectionOffset.Clockwise);
    }

    private void OnAppearance(Entity<PlasmaTurbineVisualsComponent> ent, ref AppearanceChangeEvent args)
    {
        _appearance.TryGetData<byte>(ent, PlasmaTurbineVisuals.RotorPercent, out var percent, args.Component);
        ent.Comp.Speed = percent / 100f;
    }

    private void OnShutdown(Entity<PlasmaTurbineVisualsComponent> ent, ref ComponentShutdown args)
    {
        ent.Comp.Stream = _audio.Stop(ent.Comp.Stream);
    }

    public override void FrameUpdate(float frameTime)
    {
        var query = EntityQueryEnumerator<PlasmaTurbineVisualsComponent, MetaDataComponent>();
        while (query.MoveNext(out var uid, out var comp, out var meta))
        {
            if ((meta.Flags & MetaDataFlags.Detached) != 0 || comp.Speed == 0 && comp.AudibleSpeed < 0.001f)
            {
                if (comp.Stream != null)
                    comp.Stream = _audio.Stop(comp.Stream);
                comp.AudibleSpeed = 0;
                continue;
            }

            if (comp.AudibleSpeed == comp.Speed && Exists(comp.Stream))
                continue;

            comp.AudibleSpeed = MathHelper.Lerp(comp.AudibleSpeed, comp.Speed, Math.Min(1f, frameTime * comp.PitchResponse));
            if (MathF.Abs(comp.AudibleSpeed - comp.Speed) < 0.001f)
                comp.AudibleSpeed = comp.Speed;

            var sound = comp.RunningSound;
            var pitch = Math.Max(comp.MinPitch, comp.MaxPitch * comp.AudibleSpeed);
            var gain = Math.Clamp(comp.AudibleSpeed / comp.FadeSpeed, 0.001f, 1f);
            var volume = sound.Params.Volume + 20f * MathF.Log10(gain);
            if (!TryComp<AudioComponent>(comp.Stream, out var audio))
            {
                var parameters = sound.Params.WithLoop(true).WithPitchScale(pitch).WithVolume(volume);
                comp.Stream = _audio.PlayPvs(sound, uid, parameters)?.Entity;
                continue;
            }

            ((IAudioSource) audio).Pitch = pitch;
            _audio.SetVolume(comp.Stream, volume, audio);
        }
    }
}
