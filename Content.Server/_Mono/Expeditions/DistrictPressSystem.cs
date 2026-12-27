using Content.Server.Materials;
using Content.Server.PowerCell;
using Content.Shared._Mono.Expeditions;
using Content.Shared.ActionBlocker;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Lathe;
using Content.Shared.Materials;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Popups;
using Content.Shared.PowerCell;
using Robust.Server.Audio;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class DistrictPressComponent : Component
{
    /// <summary>
    /// Loose wrecks the dies can take. Yield comes from the wreck's actual material composition.
    /// </summary>
    [DataField(required: true)]
    public HashSet<EntProtoId> Scrap = new();

    [DataField(required: true)]
    public float Recovery;

    [DataField(required: true)]
    public float Charge;

    [DataField(required: true)]
    public TimeSpan Delay;

    [DataField(required: true)]
    public SoundSpecifier Stroke = default!;

    public DoAfterId? Cycle;
}

public sealed partial class DistrictPressSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _actions = default!;
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private ExpeditionSquadSystem _squads = default!;
    [Dependency] private MaterialStorageSystem _materials = default!;
    [Dependency] private PowerCellSystem _cells = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DistrictPressComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<DistrictPressComponent, InteractUsingEvent>(OnLoad);
        SubscribeLocalEvent<DistrictPressComponent, InteractHandEvent>(OnHaul);
        SubscribeLocalEvent<DistrictPressComponent, PowerCellSlotEmptyEvent>(OnCellRemoved);
        SubscribeLocalEvent<DistrictPressComponent, DistrictPressDoAfterEvent>(OnPressed);
    }

    private void OnExamined(Entity<DistrictPressComponent> ent, ref ExaminedEvent args)
    {
        if (args.IsInDetailsRange)
            args.PushText(Loc.GetString("district-press-feed"));
    }

    private void OnLoad(Entity<DistrictPressComponent> ent, ref InteractUsingEvent args)
    {
        if (!args.Handled && _hands.IsHolding(args.User, args.Used))
            args.Handled = Start(ent, args.User, args.Used);
    }

    private void OnHaul(Entity<DistrictPressComponent> ent, ref InteractHandEvent args)
    {
        if (!args.Handled && TryComp<PullerComponent>(args.User, out var puller) && puller.Pulling is { } scrap)
            args.Handled = Start(ent, args.User, scrap);
    }

    private bool CanFeed(Entity<DistrictPressComponent> ent, EntityUid user, EntityUid scrap)
    {
        if (TerminatingOrDeleted(ent) || TerminatingOrDeleted(scrap) || EntityManager.IsQueuedForDeletion(scrap) ||
            EntityManager.IsQueuedForDeletion(ent) || EntityManager.IsQueuedForDeletion(user) ||
            MetaData(scrap).EntityPrototype is not { } proto || !ent.Comp.Scrap.Contains(proto.ID) ||
            !Transform(ent).Anchored || !_actions.CanComplexInteract(user) ||
            !_interaction.InRangeAndAccessible(user, ent.Owner))
            return false;

        if (_hands.IsHolding(user, scrap))
            return _hands.CanDrop(user, scrap);

        return _hands.GetActiveItem(user) == null && !Transform(scrap).Anchored &&
               TryComp<PullableComponent>(scrap, out var load) && load.Puller == user &&
               _interaction.InRangeAndAccessible(user, scrap) && _interaction.InRangeAndAccessible(ent.Owner, scrap);
    }

    private bool Start(Entity<DistrictPressComponent> ent, EntityUid user, EntityUid scrap)
    {
        if (!CanFeed(ent, user, scrap))
            return false;

        if (_doAfter.IsRunning(ent.Comp.Cycle))
        {
            _popup.PopupEntity(Loc.GetString("district-press-busy"), ent, user);
            return true;
        }

        if (!_cells.HasCharge(ent, ent.Comp.Charge, user: user))
            return true;

        var cycle = new DoAfterArgs(EntityManager, user, ent.Comp.Delay, new DistrictPressDoAfterEvent(), ent, ent, scrap)
        {
            NeedHand = true,
            BreakOnDamage = true,
            BreakOnMove = true,
        };
        if (!_doAfter.TryStartDoAfter(cycle, out ent.Comp.Cycle))
            ent.Comp.Cycle = null;
        else if (ent.Comp.Cycle != null)
            _appearance.SetData(ent, LatheVisuals.IsRunning, true);

        return true;
    }

    private void OnCellRemoved(Entity<DistrictPressComponent> ent, ref PowerCellSlotEmptyEvent args)
    {
        if (_doAfter.IsRunning(ent.Comp.Cycle))
            _doAfter.Cancel(ent.Comp.Cycle);
    }

    private void OnPressed(Entity<DistrictPressComponent> ent, ref DistrictPressDoAfterEvent args)
    {
        if (args.Handled || args.DoAfter.Id != ent.Comp.Cycle)
            return;

        ent.Comp.Cycle = null;
        _appearance.SetData(ent, LatheVisuals.IsRunning, false);
        if (args.Cancelled || args.Used is not { } scrap || !CanFeed(ent, args.User, scrap) ||
            !TryComp<PhysicalCompositionComponent>(scrap, out var parts) ||
            !_cells.TryUseCharge(ent, ent.Comp.Charge, user: args.User))
            return;

        args.Handled = true;
        QueueDel(scrap);
        var output = Transform(args.User).Coordinates;
        foreach (var (material, amount) in parts.MaterialComposition)
            _materials.SpawnMultipleFromMaterial((int) (amount * ent.Comp.Recovery), material, output);

        _audio.PlayPvs(ent.Comp.Stroke, ent);
        _squads.HearAlarm(ent, ent.Comp.Stroke);
    }
}
