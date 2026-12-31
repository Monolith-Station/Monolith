using Content.Server.PowerCell;
using Content.Shared._Mono.Expeditions;
using Content.Shared.ActionBlocker;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Eye.Blinding.Components;
using Content.Shared.Flash.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Light.Components;
using Content.Shared.Paper;
using Content.Shared.Popups;
using Content.Shared.PowerCell.Components;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class DistrictFiledClaimComponent : Component;

[RegisterComponent]
public sealed partial class DistrictCarbonComponent : Component
{
    [DataField(required: true)]
    public TimeSpan TraceTime;

    /// <summary>
    /// The original load or drop slip. Stays off the network until someone traces the impression.
    /// </summary>
    public string? TracedText;
}

public sealed partial class DistrictCarbonSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _actions = default!;
    [Dependency] private PowerCellSystem _cells = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;
    [Dependency] private PaperSystem _paper = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DistrictCarbonComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<DistrictCarbonComponent, InteractUsingEvent>(OnLight, after: [typeof(PaperSystem)]);
        SubscribeLocalEvent<DistrictCarbonComponent, DoAfterAttemptEvent<DistrictCarbonEvent>>(OnTraceAttempt);
        SubscribeLocalEvent<DistrictCarbonComponent, DistrictCarbonEvent>(OnTraced);
    }

    private void OnExamine(Entity<DistrictCarbonComponent> ent, ref ExaminedEvent args)
    {
        if (args.IsInDetailsRange && ent.Comp.TracedText != null)
            args.PushText(Loc.GetString("district-carbon-examine"));
    }

    private bool CanTrace(EntityUid sheet, EntityUid user, EntityUid light)
    {
        return !EntityManager.IsQueuedForDeletion(sheet) && !EntityManager.IsQueuedForDeletion(light) &&
               !EntityManager.IsQueuedForDeletion(user) && _hands.GetActiveItem(user) == light &&
               ((MetaData(sheet).Flags & MetaDataFlags.InContainer) == 0 || _hands.IsHolding(user, sheet)) &&
               _actions.CanComplexInteract(user) && _actions.CanUseHeldEntity(user, light);
    }

    private bool Lit(EntityUid light)
    {
        if (!_lights.TryGetLight(light, out var lamp) || !lamp.Enabled || lamp.Energy <= 0 || lamp.Radius <= 0)
            return false;

        if (TryComp<UnpoweredFlashlightComponent>(light, out var flashlight))
            return flashlight.LightOn;

        return HasComp<HandheldLightComponent>(light) &&
               (!TryComp<PowerCellSlotComponent>(light, out var slot) || _cells.HasCharge(light, float.Epsilon, slot));
    }

    private bool CanRead(EntityUid sheet, EntityUid user, EntityUid light) =>
        !HasComp<FlashedComponent>(user) && (!TryComp<BlindableComponent>(user, out var eyes) || !eyes.IsBlind) &&
        CanTrace(sheet, user, light) && Lit(light);

    private void OnLight(Entity<DistrictCarbonComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || ent.Comp.TracedText == null ||
            !HasComp<HandheldLightComponent>(args.Used) && !HasComp<UnpoweredFlashlightComponent>(args.Used) ||
            !CanTrace(ent, args.User, args.Used) || !_interaction.InRangeAndAccessible(args.User, ent.Owner))
            return;

        args.Handled = true;
        if (!Lit(args.Used))
        {
            _popup.PopupEntity(Loc.GetString("district-carbon-dark"), ent, args.User);
            return;
        }

        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, ent.Comp.TraceTime,
            new DistrictCarbonEvent(), ent, ent, args.Used)
        {
            NeedHand = true,
            BreakOnDamage = true,
            BreakOnMove = true,
            AttemptFrequency = AttemptFrequency.EveryTick,
        });
    }

    private void OnTraceAttempt(Entity<DistrictCarbonComponent> ent, ref DoAfterAttemptEvent<DistrictCarbonEvent> args)
    {
        if (ent.Comp.TracedText == null || args.Event.Used is not { } light || !CanRead(ent, args.Event.User, light))
            args.Cancel();
    }

    private void OnTraced(Entity<DistrictCarbonComponent> ent, ref DistrictCarbonEvent args)
    {
        if (args.Handled || args.Cancelled || ent.Comp.TracedText is not { } text || args.Used is not { } light ||
            !CanRead(ent, args.User, light) || !_interaction.InRangeAndAccessible(args.User, ent.Owner) ||
            !TryComp<PaperComponent>(ent, out var paper) || !paper.EditingDisabled)
            return;

        args.Handled = true;
        ent.Comp.TracedText = null;
        _paper.SetContent((ent, paper), text);
        _popup.PopupEntity(Loc.GetString("district-carbon-traced"), ent, args.User);
    }
}
