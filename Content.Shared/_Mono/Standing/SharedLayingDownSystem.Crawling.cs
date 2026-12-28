using Content.Shared.Alert;
using Content.Shared.Buckle.Components;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Hands;
using Content.Shared.Hands.Components;
using Content.Shared._Mono.Traits;
using Content.Shared.Movement.Events;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.StatusEffect;
using Content.Shared.Stunnable;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Serialization;

namespace Content.Shared._White.Standing;

public abstract partial class SharedLayingDownSystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private StaminaSystem _stamina = default!;
    [Dependency] private StatusEffectsSystem _status = default!;
    [Dependency] private AlertsSystem _alerts = default!;
    [Dependency] protected SharedCombatModeSystem Combat = default!;

    private const string KnockdownAlert = "Knockdown";

    private void InitializeCrawling()
    {
        SubscribeLocalEvent<LayingDownComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshMovementSpeed);
        SubscribeLocalEvent<LayingDownComponent, RefreshWeightlessModifiersEvent>(OnRefreshWeightlessModifier);
        SubscribeLocalEvent<LayingDownComponent, RefreshFrictionModifiersEvent>(OnRefreshFriction);
        SubscribeLocalEvent<LayingDownComponent, TileFrictionEvent>(OnTileFriction);
        SubscribeLocalEvent<LayingDownComponent, DidEquipHandEvent>(OnHandsChanged);
        SubscribeLocalEvent<LayingDownComponent, DidUnequipHandEvent>(OnHandsChanged);
        SubscribeLocalEvent<LayingDownComponent, HandCountChangedEvent>(OnHandsChanged);
        SubscribeLocalEvent<LayingDownComponent, DamageChangedEvent>(OnDamaged, before: new[] { typeof(SharedDoAfterSystem) });
        SubscribeLocalEvent<LayingDownComponent, StatusEffectEndedEvent>(OnStatusEnded);
        SubscribeLocalEvent<LayingDownComponent, BuckleAttemptEvent>(OnBuckleAttempt);
        SubscribeLocalEvent<LayingDownComponent, KnockedDownAlertEvent>(OnKnockedDownAlert);
        SubscribeAllEvent<ForceStandUpEvent>(OnForceStandUp);
    }

    private void OnBuckleAttempt(Entity<LayingDownComponent> ent, ref BuckleAttemptEvent args)
    {
        if (args.User == ent.Owner && ent.Comp.StandBlockedUntil > _timing.CurTime && _standing.IsDown(ent))
            args.Cancelled = true;
    }

    private void OnDowned(Entity<LayingDownComponent> ent, ref DownedEvent args)
    {
        if (_timing.ApplyingState || !CanChangePosture(ent))
            return;

        DelayStanding(ent);
        if (!_status.HasStatusEffect(ent, "KnockedDown"))
            _alerts.ShowAlert(ent, KnockdownAlert);
    }

    private void OnStatusEnded(EntityUid uid, LayingDownComponent component, StatusEffectEndedEvent args)
    {
        if (args.Key == "KnockedDown" && _standing.IsDown(uid) && CanChangePosture(uid) && CanLieDown(uid))
            _alerts.ShowAlert(uid, KnockdownAlert);
    }

    private void OnStood(Entity<LayingDownComponent> ent, ref StoodEvent args)
    {
        if (!_timing.ApplyingState)
            ClearCrawling(ent);
    }

    private void ClearCrawling(EntityUid uid)
    {
        CancelStand(uid);
        _alerts.ClearAlert(uid, KnockdownAlert);
    }

    private void DelayStanding(Entity<LayingDownComponent> ent)
    {
        var until = _timing.CurTime + ent.Comp.KnockdownDuration;
        if (until <= ent.Comp.StandBlockedUntil)
            return;

        ent.Comp.StandBlockedUntil = until;
        Dirty(ent);
    }

    private void OnDamaged(Entity<LayingDownComponent> ent, ref DamageChangedEvent args)
    {
        if (_timing.ApplyingState || !args.InterruptsDoAfters || !args.DamageIncreased || args.DamageDelta == null ||
            !TryComp<StandingStateComponent>(ent, out var standing) || standing.Standing ||
            args.DamageDelta.GetTotal() < ent.Comp.DamageThreshold || !CanChangePosture(ent))
            return;

        DelayStanding(ent);
        if (standing.StandUpDoAfter.HasValue)
            EnsureComp<PendingStandComponent>(ent);
    }

    private void OnHandsChanged(EntityUid uid, LayingDownComponent component, EntityEventArgs args)
    {
        if (!_timing.ApplyingState && _standing.IsDown(uid))
            _movement.RefreshMovementSpeedModifiers(uid);
    }

    private void OnRefreshMovementSpeed(Entity<LayingDownComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (ent.Comp.LifeStage > ComponentLifeStage.Running || !_standing.IsDown(ent))
            return;

        var modifier = ent.Comp.SpeedModify;
        if (TryComp<HandsComponent>(ent, out var hands))
            modifier *= hands.Count == 0 ? 0f : (float) hands.CountFreeHands() / hands.Count;

        // LayingDownModifier minimum speed check
        if (TryComp<LayingDownModifierComponent>(ent, out var comp))
            modifier = MathF.Max(modifier, comp.HandsPenaltyMinSpeed);

        args.ModifySpeed(modifier);
    }

    private void OnRefreshWeightlessModifier(Entity<LayingDownComponent> ent, ref RefreshWeightlessModifiersEvent args)
    {
        if (ent.Comp.LifeStage <= ComponentLifeStage.Running && _standing.IsDown(ent))
            args.ModifyAcceleration(1f, ent.Comp.WeightlessModifier);
    }

    private void OnRefreshFriction(Entity<LayingDownComponent> ent, ref RefreshFrictionModifiersEvent args)
    {
        if (ent.Comp.LifeStage > ComponentLifeStage.Running || !_standing.IsDown(ent))
            return;

        args.ModifyFriction(ent.Comp.FrictionModifier);
        args.ModifyAcceleration(ent.Comp.FrictionModifier);
    }

    private void OnTileFriction(Entity<LayingDownComponent> ent, ref TileFrictionEvent args)
    {
        if (_standing.IsDown(ent) && !HasComp<KnockedDownComponent>(ent))
            args.Modifier *= ent.Comp.FrictionModifier;
    }

    private bool CanFinishStanding(Entity<LayingDownComponent> ent, StandingStateComponent standing)
    {
        if (standing.Standing || ent.Comp.StandBlockedUntil > _timing.CurTime || !CanChangePosture(ent) ||
            HasComp<KnockedDownComponent>(ent) || HasComp<StunnedComponent>(ent) || !_blocker.CanMove(ent))
            return false;

        if (_standing.HasRoomToStand((ent, standing)))
            return true;

        _popup.PopupClient(Loc.GetString("knockdown-component-stand-no-room"), ent, ent, PopupType.SmallCaution);
        return false;
    }

    private void OnKnockedDownAlert(Entity<LayingDownComponent> ent, ref KnockedDownAlertEvent args)
    {
        if (args.Handled || !TryComp<StandingStateComponent>(ent, out var standing) || standing.Standing)
            return;

        args.Handled = true;
        if (standing.StandUpDoAfter.HasValue)
            TryForceStand(ent, standing);
        else
            TryStandUp(ent, ent.Comp, standing);
    }

    private void OnForceStandUp(ForceStandUpEvent ev, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } uid || !Combat.IsInCombatMode(uid) ||
            !TryComp<LayingDownComponent>(uid, out var laying) || !TryComp<StandingStateComponent>(uid, out var standing))
            return;

        TryForceStand((uid, laying), standing);
    }

    private void TryForceStand(Entity<LayingDownComponent> ent, StandingStateComponent standing)
    {
        if (!CanFinishStanding(ent, standing) || !_standing.CanStand(ent) ||
            !TryComp<HandsComponent>(ent, out var hands) || !hands.IsAnyHandFree() ||
            !TryComp<StaminaComponent>(ent, out var stamina))
            return;

        var cost = ent.Comp.ForceStandStamina;
        if (stamina.StaminaDamage + cost >= stamina.CritThreshold || !_stamina.TryTakeStamina(ent, cost, stamina))
        {
            _popup.PopupClient(Loc.GetString("knockdown-component-pushup-failure"), ent, ent, PopupType.SmallCaution);
            return;
        }

        _standing.Stand(ent, standing, force: true);
        _audio.PlayPredicted(ent.Comp.ForceStandSound, ent, ent);
        _popup.PopupClient(Loc.GetString("knockdown-component-pushup-success"), ent, ent);
    }
}

public sealed partial class KnockedDownAlertEvent : BaseAlertEvent;

[Serializable, NetSerializable]
public sealed class ForceStandUpEvent : EntityEventArgs;
