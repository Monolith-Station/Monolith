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
using Content.Shared.Verbs;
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

    [DataField(required: true)]
    public TimeSpan SlowDelay;

    [DataField(required: true)]
    public SoundSpecifier SlowStroke = default!;

    public DoAfterId? Cycle;
    public bool SlowCycle;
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
        SubscribeLocalEvent<DistrictPressComponent, GetVerbsEvent<InteractionVerb>>(OnGetVerbs);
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

    private void OnGetVerbs(Entity<DistrictPressComponent> ent, ref GetVerbsEvent<InteractionVerb> args)
    {
        if (args.Hands == null || !args.CanAccess || !args.CanInteract || !args.CanComplexInteract ||
            _doAfter.IsRunning(ent.Comp.Cycle) || GetFeed(args.User) is not { } scrap || !CanFeed(ent, args.User, scrap))
            return;

        var user = args.User;
        args.Verbs.Add(new InteractionVerb
        {
            Text = Loc.GetString("district-press-slow-stroke"),
            Act = () =>
            {
                if (GetFeed(user) == scrap)
                    Start(ent, user, scrap, slow: true);
            },
        });
    }

    private EntityUid? GetFeed(EntityUid user)
    {
        if (_hands.GetActiveItem(user) is { } held)
            return _actions.CanUseHeldEntity(user, held) ? held : null;

        return TryComp<PullerComponent>(user, out var puller) ? puller.Pulling : null;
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
               TryComp<PullerComponent>(user, out var puller) && puller.Pulling == scrap &&
               TryComp<PullableComponent>(scrap, out var load) && load.Puller == user &&
               _interaction.InRangeAndAccessible(user, scrap) && _interaction.InRangeAndAccessible(ent.Owner, scrap);
    }

    private bool Start(Entity<DistrictPressComponent> ent, EntityUid user, EntityUid scrap, bool slow = false)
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

        var delay = slow ? ent.Comp.SlowDelay : ent.Comp.Delay;
        var cycle = new DoAfterArgs(EntityManager, user, delay, new DistrictPressDoAfterEvent(), ent, ent, scrap)
        {
            NeedHand = true,
            BreakOnDamage = true,
            BreakOnMove = true,
        };
        ent.Comp.SlowCycle = slow;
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

        var stroke = ent.Comp.SlowCycle ? ent.Comp.SlowStroke : ent.Comp.Stroke;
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

        _audio.PlayPvs(stroke, ent);
        _squads.HearAlarm(ent, stroke);
    }
}
