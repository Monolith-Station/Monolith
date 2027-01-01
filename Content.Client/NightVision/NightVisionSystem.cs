using Content.Client.Overlays;
// Mono Start
using Content.Shared._Mono.ArmoredVehicle;
using Content.Shared.Buckle.Components;
using Content.Shared.Movement.Components;
// Mono End
using Content.Shared.GameTicking;
using Content.Shared.NightVision;
using Content.Shared.Overlays;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Player;

namespace Content.Client.NightVision;

/// <inheritdoc/>
public sealed partial class NightVisionSystem : SharedNightVisionSystem
{
    [Dependency] private IOverlayManager _overlayMan = default!;
    [Dependency] private IPlayerManager _player = default!;

    private NightVisionOverlay _overlay = default!;

    public override void Initialize()
    {
        base.Initialize();

        _overlay = new NightVisionOverlay();

        SubscribeLocalEvent<LocalPlayerAttachedEvent>(OnPlayerAttached);
        SubscribeLocalEvent<LocalPlayerDetachedEvent>(OnPlayerDetached);
        SubscribeLocalEvent<NightVisionComponent, AfterAutoHandleStateEvent>(OnHandleState);
        SubscribeLocalEvent<RelayInputMoverComponent, ComponentRemove>(OnDriverExit); // Mono
        SubscribeNetworkEvent<RoundRestartCleanupEvent>(OnRoundRestart);
    }

    private void OnPlayerAttached(LocalPlayerAttachedEvent args)
    {
        RefreshOverlay(args.Entity);
    }

    private void OnPlayerDetached(LocalPlayerDetachedEvent args)
    {
        Deactivate(_player.LocalEntity);
    }

    private void OnHandleState(Entity<NightVisionComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        // Mono Start
        if (HasComp<ArmoredDriverSeatComponent>(ent) && _player.LocalEntity is { } user &&
            TryComp<BuckleComponent>(user, out var buckle) && buckle.BuckledTo == ent.Owner)
        {
            RefreshOverlay(user);
            return;
        }
        // Mono End
        RefreshOverlay(ent);
    }

    // Mono Start
    private void OnDriverExit(Entity<RelayInputMoverComponent> ent, ref ComponentRemove args)
    {
        RefreshOverlay(ent);
    }
    // Mono End

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        var localPlayer = _player.LocalSession?.AttachedEntity;
        if (localPlayer != null)
            Deactivate(localPlayer.Value);
    }

    /// <summary>
    /// Update the state of the overlay. Add/remove/modify based on <see cref="NightVisionComponent"/>s if any.
    /// </summary>
    /// <param name="entity">The entity to have an overlay added/removed from.</param>
    /// <param name="entities">A list of entities with a <see cref="NightVisionComponent"/>.</param>
    private void Update(EntityUid entity, List<Entity<NightVisionComponent>> entities)
    {
        if (entity != _player.LocalSession?.AttachedEntity)
            return;

// Find the component with the lowest noise.
        NightVisionComponent? nvision = null;
        foreach (var ent in entities)
        {
            if (!ent.Comp.Enabled)
                continue;

            if (ent.Comp.RelayOverlay == (ent.Owner == entity))
                continue;

            nvision = ent.Comp;

            // Take the first priority component
            if (ent.Comp.Prioritized)
                break;
        }

        // There is no active night vision components, so we disable the overlay.
        if (nvision == null)
        {
            Deactivate(entity);
            return;
        }

        // Relay all the settings from the component.
        _overlay.SetParameters(
            nvision.LightingColor,
            nvision.PhosphorColor,
            nvision.GoggleEffect,
            nvision.ViewCircleRadius,
            nvision.ViewCircleSpacing,
            nvision.ViewCircleCount,
            nvision.Amplification);

        if (!_overlayMan.HasOverlay<NightVisionOverlay>())
            _overlayMan.AddOverlay(_overlay);
    }

    private void Deactivate(EntityUid? ent)
    {
        if (ent != _player.LocalSession?.AttachedEntity)
            return;

        _overlayMan.RemoveOverlay(_overlay);
    }

    protected override void RefreshOverlay(EntityUid target)
    {
        if (target != _player.LocalSession?.AttachedEntity)
            return;
        var ev = new RefreshNightVisionEvent();
        RaiseLocalEvent(target, ref ev);

        // Mono Start
        if (TryComp<RelayInputMoverComponent>(target, out var relay) && relay.LifeStage <= ComponentLifeStage.Running &&
            TryComp<BuckleComponent>(target, out var buckle) && buckle.BuckledTo is { } seat &&
            HasComp<ArmoredDriverSeatComponent>(seat) && TryComp<NightVisionComponent>(seat, out var optics) && optics.Enabled)
            ev.Entities.Insert(0, (seat, optics));
        // Mono End

        if (ev.Entities.Count > 0)
            Update(target, ev.Entities);
        else
            Deactivate(target);
    }
}
