using Content.Shared._EinsteinEngines.Silicon.Components;
using Content.Shared._Mono.Damage;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Damage;
using Content.Shared.Ghost;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Client.Audio;
using Robust.Client.UserInterface;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Timing;

namespace Content.Client.UserInterface.Systems.DamageOverlays;

public sealed partial class DamageOverlayUiController
{
    [Dependency] private IAudioManager _audio = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;

    [UISystemDependency] private AudioSystem _sounds = default!;

    private static ProtoId<DamageFeedbackPrototype> _settingsId = "Default";
    private MobStateComponent? _attachedMob;
    private EntityUid? _breathing;
    private NetEntity? _deadBody;
    private DamageFeedbackPrototype? _feedback;
    private TimeSpan _start;
    private bool _dying;
    private float? _baseGain;
    private float _criticalGain = 1f;
    private float _appliedGain;

    private void RememberBody(EntityUid entity)
    {
        if (_overlay.State == MobState.Dead && EntityManager.TryGetNetEntity(entity, out var body))
            _deadBody = body;
    }

    private void CheckBodyReturn(EntityUid entity)
    {
        if (_deadBody == null || EntityManager.HasComponent<GhostComponent>(entity))
            return;

        if (_overlay.State is MobState.Alive or MobState.Critical && EntityManager.GetNetEntity(entity) == _deadBody)
            StartFeedback(false);
        _deadBody = null;
    }

    private Color DefaultBloodColor(EntityPrototype? prototype, DamageFeedbackPrototype settings)
    {
        if (prototype != null)
        {
            foreach (var (id, _) in _prototypes.EnumerateAllParents<EntityPrototype>(prototype.ID, includeSelf: true))
            {
                if (!_prototypes.TryGetMapping<EntityPrototype>(id, out var mapping) ||
                    !mapping.TryGet("components", out SequenceDataNode? components))
                    continue;

                foreach (var node in components)
                {
                    if (node is MappingDataNode data &&
                        data.TryGet("type", out ValueDataNode? type) && type.Value == "Bloodstream" &&
                        data.TryGet("bloodReagent", out ValueDataNode? blood) &&
                        _prototypes.TryIndex<ReagentPrototype>(blood.Value, out var reagent))
                        return reagent.SubstanceColor;
                }
            }
        }
        return _prototypes.Index(settings.DefaultBlood).SubstanceColor;
    }

    private void SetFeedbackState(EntityUid entity, MobStateComponent mob, DamageableComponent damageable)
    {
        if (_attachedMob != mob)
        {
            _attachedMob = mob;
            var profile = _prototypes.Index(_settingsId);
            var synthetic = damageable.DamageContainerID is { } container && profile.SyntheticContainers.Contains(container)
                            || EntityManager.HasComponent<SiliconComponent>(entity);
            var tint = synthetic
                ? profile.SensorTint
                : DefaultBloodColor(EntityManager.GetComponent<MetaDataComponent>(entity).EntityPrototype, profile);
            _overlay.SetProfile(synthetic, tint, profile);
        }

        var state = mob.CurrentState;
        var previous = _overlay.State;
        if (previous == state)
            return;

        _overlay.State = state;
        if (_breathing != null)
            _breathing = _sounds.Stop(_breathing);
        if (state == MobState.Critical)
        {
            var settings = _prototypes.Index(_settingsId);
            _criticalGain = settings.CriticalGain;
            if (!_overlay.Synthetic && EntityManager.HasComponent<InternalsComponent>(entity))
                _breathing = _sounds.PlayGlobal(settings.Breathing, Filter.Local(), false)?.Entity;
        }

        if (state == MobState.Dead && previous != MobState.Invalid)
            StartFeedback(true);
        else if (previous == MobState.Dead && state is MobState.Alive or MobState.Critical)
            StartFeedback(false);
    }

    private void StartFeedback(bool dying)
    {
        _feedback = _prototypes.Index(_settingsId);
        _dying = dying;
        _start = _timing.RealTime;
        UpdateFeedback();
    }

    public override void FrameUpdate(FrameEventArgs args)
    {
        if (_attachedMob is { Deleted: false } mob && mob.CurrentState != _overlay.State && _playerManager.LocalEntity is { } entity)
            UpdateOverlays(entity, mob);

        if (_feedback != null || _overlay.State == MobState.Critical || _baseGain != null)
            UpdateFeedback();
    }

    private void UpdateFeedback()
    {
        var gain = 1f;
        if (_feedback is { } settings)
        {
            var elapsed = (float) (_timing.RealTime - _start).TotalSeconds;
            var duration = _dying ? settings.DeathDuration : settings.RevivalDuration;
            var remaining = 1f - Math.Clamp(elapsed / duration, 0f, 1f);
            _overlay.Death = _dying ? remaining : 0f;
            _overlay.Revival = _dying ? 0f : remaining;
            gain = _dying
                ? 1f - (1f - settings.DeathGain) * MathF.Min(1f, remaining * 1.6f)
                : Math.Clamp((elapsed - settings.SilenceDuration) / settings.HearingFade, 0f, 1f);
            if (remaining == 0f && gain == 1f)
                _feedback = null;
        }

        if (_overlay.State == MobState.Critical)
            gain *= 1f - (1f - _criticalGain) * _overlay.CritLevel;
        if (_baseGain == null || _audio.BaseGain != _appliedGain)
            _baseGain = _audio.BaseGain;
        _appliedGain = _baseGain.Value * gain;
        if (_audio.BaseGain != _appliedGain)
            _audio.SetMasterGain(_appliedGain);
        if (gain == 1f)
            _baseGain = null;
    }

    private void ResetFeedback()
    {
        if (_breathing != null)
            _breathing = _sounds.Stop(_breathing);
        if (_baseGain is { } gain && _audio.BaseGain == _appliedGain)
            _audio.SetMasterGain(gain);
        _baseGain = null;
        _feedback = null;
        _attachedMob = null;
        _overlay.Reset();
    }
}
