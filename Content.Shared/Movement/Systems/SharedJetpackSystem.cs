using Content.Shared.Actions;
using Content.Shared._CE.ZLevels.Core.Components; // Mono/CE: planet (z-level map) detection
using Content.Shared._EE.CCVar; // EE
using Content.Shared.Gravity;
using Content.Shared.Input; // Mono/CE
using Content.Shared.Interaction.Events;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Events;
using Content.Shared.Popups;
using Robust.Shared.Configuration; // EE
using Robust.Shared.Containers;
using Robust.Shared.Input; // Mono/CE
using Robust.Shared.Input.Binding; // Mono/CE
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player; // Mono/CE
using Robust.Shared.Serialization;
using Content.Shared.Clothing;
using JetBrains.Annotations; // Mono

namespace Content.Shared.Movement.Systems;

public abstract partial class SharedJetpackSystem : EntitySystem
{
    [Dependency] private MovementSpeedModifierSystem _movementSpeedModifier = default!;
    [Dependency] protected SharedAppearanceSystem Appearance = default!;
    [Dependency] protected SharedContainerSystem Container = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private ActionContainerSystem _actionContainer = default!;
    [Dependency] private IConfigurationManager _config = default!; // EE
    [Dependency] private SharedGravitySystem _gravity = default!; // Mono

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<JetpackComponent, GetItemActionsEvent>(OnJetpackGetAction);
        SubscribeLocalEvent<JetpackComponent, DroppedEvent>(OnJetpackDropped);
        SubscribeLocalEvent<JetpackComponent, ToggleJetpackEvent>(OnJetpackToggle);

        SubscribeLocalEvent<JetpackUserComponent, RefreshWeightlessModifiersEvent>(OnJetpackUserWeightlessMovement);
        SubscribeLocalEvent<JetpackUserComponent, CanWeightlessMoveEvent>(OnJetpackUserCanWeightless);
        SubscribeLocalEvent<JetpackUserComponent, IsWeightlessEvent>(OnJetpackUserIsWeightless); // Mono/CE
        SubscribeLocalEvent<JetpackUserComponent, MagbootsToggledEvent>(OnJetpackUserMagbootsToggled); // Mono
        SubscribeLocalEvent<JetpackUserComponent, EntParentChangedMessage>(OnJetpackUserEntParentChanged);
        SubscribeLocalEvent<JetpackComponent, EntGotInsertedIntoContainerMessage>(OnJetpackMoved);

        SubscribeLocalEvent<GravityChangedEvent>(OnJetpackUserGravityChanged);
        SubscribeLocalEvent<JetpackComponent, MapInitEvent>(OnMapInit);

        CommandBinds.Builder
            .Bind(ContentKeyFunctions.ShuttleAscend, new JetpackVerticalCmdHandler(this, ascend: true))
            .Bind(ContentKeyFunctions.ShuttleDescend, new JetpackVerticalCmdHandler(this, ascend: false))
            .Register<SharedJetpackSystem>();
    }

    public override void Shutdown()
    {
        base.Shutdown();
        CommandBinds.Unregister<SharedJetpackSystem>();
    }

    private void SetJetpackVerticalInput(EntityUid user, bool ascend, bool held)
    {
        if (!TryComp<JetpackUserComponent>(user, out var jetpackUser))
            return;

        if (ascend)
        {
            if (jetpackUser.AscendHeld == held)
                return;
            jetpackUser.AscendHeld = held;
        }
        else
        {
            if (jetpackUser.DescendHeld == held)
                return;
            jetpackUser.DescendHeld = held;
        }

        Dirty(user, jetpackUser); // Server networks the held state to the client for prediction.
    }

    private sealed class JetpackVerticalCmdHandler : InputCmdHandler
    {
        private readonly SharedJetpackSystem _system;
        private readonly bool _ascend;

        public JetpackVerticalCmdHandler(SharedJetpackSystem system, bool ascend)
        {
            _system = system;
            _ascend = ascend;
        }

        public override bool HandleCmdMessage(IEntityManager entManager, ICommonSession? session, IFullInputCmdMessage message)
        {
            if (session?.AttachedEntity is { } user)
                _system.SetJetpackVerticalInput(user, _ascend, message.State == BoundKeyState.Down);

            return false;
        }
    }

    private void OnJetpackUserWeightlessMovement(Entity<JetpackUserComponent> ent, ref RefreshWeightlessModifiersEvent args)
    {
        // Yes this bulldozes the values but primarily for backwards compat atm.
        args.WeightlessAcceleration = ent.Comp.WeightlessAcceleration;
        args.WeightlessModifier = ent.Comp.WeightlessModifier;
        args.WeightlessFriction = ent.Comp.WeightlessFriction;
        args.WeightlessFrictionNoInput = ent.Comp.WeightlessFrictionNoInput;
    }

    private void OnMapInit(EntityUid uid, JetpackComponent component, MapInitEvent args)
    {
        _actionContainer.EnsureAction(uid, ref component.ToggleActionEntity, component.ToggleAction);
        Dirty(uid, component);
    }

    private void OnJetpackUserGravityChanged(ref GravityChangedEvent ev)
    {
        if (_config.GetCVar(EECCVars.JetpackEnableAnywhere)) // EE
            return; // EE

        var gridUid = ev.ChangedGridIndex;
        var jetpackQuery = GetEntityQuery<JetpackComponent>();

        // First, disable jetpacks on users
        var query = EntityQueryEnumerator<JetpackUserComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var user, out var transform))
        {
            if (transform.GridUid == gridUid && ev.HasGravity &&
                jetpackQuery.TryGetComponent(user.Jetpack, out var jetpack))
            {
                _popup.PopupClient(Loc.GetString("jetpack-to-grid"), uid, uid);

                SetEnabled(user.Jetpack, jetpack, false, uid);
            }
        }

        // Additionally, find any active jetpacks without users on the grid that need to be disabled
        if (ev.HasGravity)
        {
            var activeJetpackQuery = EntityQueryEnumerator<ActiveJetpackComponent, JetpackComponent, TransformComponent>();

            while (activeJetpackQuery.MoveNext(out var jetpackUid, out _, out var jetpackComponent, out var jetpackTransform))
            {
                // If the jetpack is on this grid and has no user, disable it
                if (jetpackTransform.GridUid == gridUid && !HasComp<JetpackUserComponent>(jetpackUid))
                {
                    // Check if the jetpack is being held/worn by someone
                    EntityUid? user = null;
                    Container.TryGetContainingContainer((jetpackUid, null, null), out var container);
                    user = container?.Owner;

                    SetEnabled(jetpackUid, jetpackComponent, false, user);
                }
            }
        }
    }

    private void OnJetpackDropped(EntityUid uid, JetpackComponent component, DroppedEvent args)
    {
        SetEnabled(uid, component, false, args.User);
    }

    private void OnJetpackMoved(Entity<JetpackComponent> ent, ref EntGotInsertedIntoContainerMessage args)
    {
        if (args.Container.Owner != ent.Comp.JetpackUser)
            SetEnabled(ent, ent.Comp, false, ent.Comp.JetpackUser);
    }

    private void OnJetpackUserCanWeightless(EntityUid uid, JetpackUserComponent component, ref CanWeightlessMoveEvent args)
    {
        args.CanMove = true;
    }

    /// <summary>
    /// An active jetpack makes its wearer weightless, so it drifts (weightless movement) instead
    /// of walking as if on solid ground — the actual "cancel gravity on your own" behaviour, and
    /// it works in planet gravity too since it doesn't care what the grid does.
    /// </summary>
    private void OnJetpackUserIsWeightless(Entity<JetpackUserComponent> ent, ref IsWeightlessEvent args)
    {
        if (args.Handled)
            return;

        args.IsWeightless = true;
        args.Handled = true;
    }

    private void OnJetpackUserEntParentChanged(EntityUid uid, JetpackUserComponent component, ref EntParentChangedMessage args)
    {
        // Mono Start
        if ((MetaData(uid).Flags & MetaDataFlags.Detached) != 0)
            return;
        // Mono End

        // Frontier: note - comment from upstream, dead men tell no tales
        // No and no again! Do not attempt to activate the jetpack on a grid with gravity disabled. You will not be the first or the last to try this.
        // https://discord.com/channels/310555209753690112/310555209753690112/1270067921682694234
        if (TryComp<JetpackComponent>(component.Jetpack, out var jetpack)
            && (!CanEnableOnGrid(args.Transform.GridUid)
                || !UserNotParented(uid, jetpack) // EE
                || !IsWeightlessOrPlanet(uid))) // Mono/CE: planets (grid or open map) keep it on
        {
            SetEnabled(component.Jetpack, jetpack, false, uid);

            _popup.PopupClient(Loc.GetString("jetpack-to-grid"), uid, uid);
        }
    }

    private void SetupUser(EntityUid user, EntityUid jetpackUid, JetpackComponent component)
    {
        EnsureComp<JetpackUserComponent>(user, out var userComp);
        component.JetpackUser = user;

        if (TryComp<PhysicsComponent>(user, out var physics))
            _physics.SetBodyStatus(user, physics, BodyStatus.InAir);

        userComp.Jetpack = jetpackUid;
        userComp.WeightlessAcceleration = component.Acceleration;
        userComp.WeightlessModifier = component.WeightlessModifier;
        userComp.WeightlessFriction = component.Friction;
        userComp.WeightlessFrictionNoInput = component.Friction;
        _movementSpeedModifier.RefreshWeightlessModifiers(user);
        _gravity.RefreshWeightless(user); // Mono/CE: recompute the weightless cache now the IsWeightless hook applies.
    }

    private void RemoveUser(EntityUid uid, JetpackComponent component)
    {
        if (!RemComp<JetpackUserComponent>(uid))
            return;

        component.JetpackUser = null;

        if (TryComp<PhysicsComponent>(uid, out var physics))
            _physics.SetBodyStatus(uid, physics, BodyStatus.OnGround);

        _movementSpeedModifier.RefreshWeightlessModifiers(uid);
        // Mono/CE: the JetpackUserComponent (and its IsWeightless hook) is gone now, so recompute
        // the weightless cache — otherwise it stays stuck true and the wearer floats on planet
        // gravity after turning the jetpack off.
        _gravity.RefreshWeightless(uid);
    }

    private void OnJetpackToggle(EntityUid uid, JetpackComponent component, ToggleJetpackEvent args)
    {
        if (args.Handled)
            return;

        if (TryComp(uid, out TransformComponent? xform) && !CanEnableOnGrid(xform.GridUid)
        || !IsWeightlessOrPlanet(args.Performer)) // Mono/CE
        {
            _popup.PopupClient(Loc.GetString("jetpack-no-station"), uid, args.Performer);

            return;
        }

        SetEnabled(uid, component, !IsEnabled(uid));
    }

    private void OnJetpackGetAction(EntityUid uid, JetpackComponent component, GetItemActionsEvent args)
    {
        args.AddAction(ref component.ToggleActionEntity, component.ToggleAction);
    }

    private bool IsEnabled(EntityUid uid)
    {
        return HasComp<ActiveJetpackComponent>(uid);
    }

    public void SetEnabled(EntityUid uid, JetpackComponent component, bool enabled, EntityUid? user = null)
    {
        if (user == null)
        {
            if (!Container.TryGetContainingContainer((uid, null, null), out var container))
                return;
            user = container.Owner;
        }

        bool canEnable = CanEnable(uid, user.Value, component);

        if (IsEnabled(uid) == enabled ||
            enabled && !canEnable) // Mono: i'm pretty sure that user is true here
            return;

        // EE: check if user has a parent (e.g. vehicle, duffelbag, bed)
        if (enabled && !UserNotParented(user, component))
            return;
        // End EE

        if (enabled)
        {
            SetupUser(user.Value, uid, component);
            EnsureComp<ActiveJetpackComponent>(uid);
        }
        else
        {
            RemoveUser(user.Value, component);
            RemComp<ActiveJetpackComponent>(uid);
        }


        Appearance.SetData(uid, JetpackVisuals.Enabled, enabled);
        Dirty(uid, component);
    }

    public bool IsUserFlying(EntityUid uid)
    {
        return HasComp<JetpackUserComponent>(uid);
    }

    private bool CanEnableOnGrid(EntityUid? gridUid)
    {
        // No and no again! Do not attempt to activate the jetpack on a grid with gravity disabled. You will not be the first or the last to try this.
        // https://discord.com/channels/310555209753690112/310555209753690112/1270067921682694234
        return gridUid == null // EE
        //||(!HasComp<GravityComponent>(gridUid)); // EE
            || _config.GetCVar(EECCVars.JetpackEnableAnywhere) // EE
            || IsPlanet(gridUid) // Mono
            || _config.GetCVar(EECCVars.JetpackEnableInNoGravity) // EE
            && TryComp<GravityComponent>(gridUid, out var comp) // EE
            && !comp.Enabled; // EE
    }

    // politely ignore that you can't fly with gravity on planets
    private bool IsPlanet(EntityUid? gridUid)
    {
        return gridUid is { } grid && HasComp<CEZMapComponent>(Transform(grid).MapUid);
    }

    // True whenever the entity is on a z-level (planet) map, whether it's standing on a grid
    // there or directly on the open planet map — the latter has no GridUid, which is why the
    // grid-based IsPlanet isn't enough and we check the map itself. Stepping off a grid onto
    // the open planet map used to fail this and disable the jetpack mid-air.
    private bool OverPlanet(EntityUid user)
    {
        return TryComp(user, out TransformComponent? xform) && HasComp<CEZMapComponent>(xform.MapUid);
    }

    private bool IsWeightlessOrPlanet(EntityUid user)
    {
        return _gravity.IsWeightless(user) || OverPlanet(user);
    }

    protected virtual bool CanEnable(EntityUid uid, EntityUid user, JetpackComponent component)
    {
        return IsWeightlessOrPlanet(user); // Mono/CE
    }

    // EE: check parent
    protected virtual bool UserNotParented(EntityUid? user, JetpackComponent component)
    {
        return !TryComp(user, out TransformComponent? xform)
            || xform.ParentUid == xform.GridUid
            || xform.ParentUid == xform.MapUid;
    }
    // End EE

    // Mono
    private void OnJetpackUserMagbootsToggled(EntityUid uid, JetpackUserComponent component, ref MagbootsToggledEvent args)
    {
        if (!args.State || !IsEnabled(component.Jetpack) || _gravity.IsWeightless(uid) || !TryComp<JetpackComponent>(component.Jetpack, out var jetpack))
            return;

        _popup.PopupClient(Loc.GetString("jetpack-to-grid"), uid, uid);
        SetEnabled(component.Jetpack, jetpack, false, uid);
    }
    // End Mono
}

[Serializable, NetSerializable]
public enum JetpackVisuals : byte
{
    Enabled,
}
