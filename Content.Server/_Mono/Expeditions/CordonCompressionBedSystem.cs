using Content.Server.Body.Components;
using Content.Server.Body.Systems;
using Content.Server.PowerCell;
using Content.Shared._Mono.Expeditions;
using Content.Shared.ActionBlocker;
using Content.Shared.Buckle.Components;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Popups;
using Content.Shared.PowerCell;
using Content.Shared.Verbs;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class CordonCompressionBedComponent : Component
{
    [DataField(required: true)]
    public TimeSpan Delay;

    [DataField(required: true)]
    public float ChargeCost;

    /// <summary>
    /// Active bleeding stopped by one cycle. Lost blood and wound damage stay unchanged.
    /// </summary>
    [DataField(required: true)]
    public float BleedReduction;

    public DoAfterId? Treatment;
}

public sealed partial class CordonCompressionBedSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private BloodstreamSystem _bloodstream = default!;
    [Dependency] private PowerCellSystem _cells = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<CordonCompressionBedComponent, GetVerbsEvent<InteractionVerb>>(OnGetVerbs);
        SubscribeLocalEvent<CordonCompressionBedComponent, CordonCompressionDoAfterEvent>(OnTreatmentFinished);
        SubscribeLocalEvent<CordonCompressionBedComponent, UnstrappedEvent>(OnUnstrapped);
        SubscribeLocalEvent<CordonCompressionBedComponent, PowerCellSlotEmptyEvent>(OnCellRemoved);
    }

    private void OnGetVerbs(Entity<CordonCompressionBedComponent> bed, ref GetVerbsEvent<InteractionVerb> args)
    {
        if (args.Hands == null || !args.CanAccess || !args.CanInteract || !args.CanComplexInteract ||
            _doAfter.IsRunning(bed.Comp.Treatment) || !TryGetPatient(bed, out var patient))
            return;

        var user = args.User;
        var target = patient.Owner;
        args.Verbs.Add(new InteractionVerb
        {
            Text = Loc.GetString("cordon-compression-bed-run"),
            Act = () => StartTreatment(bed, user, target),
        });
    }

    private void StartTreatment(Entity<CordonCompressionBedComponent> bed, EntityUid user, EntityUid target)
    {
        if (_doAfter.IsRunning(bed.Comp.Treatment) || !TryGetPatient(bed, out var patient) ||
            patient.Owner != target || !_blocker.CanComplexInteract(user) || !_blocker.CanInteract(user, bed) ||
            !_interaction.InRangeAndAccessible(user, bed.Owner) || !_cells.HasCharge(bed, bed.Comp.ChargeCost, user: user))
            return;

        var doAfter = new DoAfterArgs(EntityManager, user, bed.Comp.Delay, new CordonCompressionDoAfterEvent(),
            bed, target: target, used: bed)
        {
            NeedHand = true,
            BreakOnMove = true,
            BreakOnDamage = true,
        };
        if (!_doAfter.TryStartDoAfter(doAfter, out bed.Comp.Treatment))
            bed.Comp.Treatment = null;
    }

    private void OnUnstrapped(Entity<CordonCompressionBedComponent> bed, ref UnstrappedEvent args)
    {
        if (_doAfter.IsRunning(bed.Comp.Treatment))
            _doAfter.Cancel(bed.Comp.Treatment);
    }

    private void OnCellRemoved(Entity<CordonCompressionBedComponent> bed, ref PowerCellSlotEmptyEvent args)
    {
        if (_doAfter.IsRunning(bed.Comp.Treatment))
            _doAfter.Cancel(bed.Comp.Treatment);
    }

    private void OnTreatmentFinished(Entity<CordonCompressionBedComponent> bed, ref CordonCompressionDoAfterEvent args)
    {
        if (args.Handled || bed.Comp.Treatment != args.DoAfter.Id)
            return;

        bed.Comp.Treatment = null;
        if (args.Cancelled || !TryGetPatient(bed, out var patient) || patient.Owner != args.Target ||
            EntityManager.IsQueuedForDeletion(args.User) || !_blocker.CanComplexInteract(args.User) ||
            !_interaction.InRangeAndAccessible(args.User, bed.Owner) ||
            !_cells.TryUseCharge(bed, bed.Comp.ChargeCost, user: args.User))
            return;

        args.Handled = true;
        if (!TryGetPatient(bed, out patient) || patient.Owner != args.Target ||
            !_bloodstream.TryModifyBleedAmount(patient, -bed.Comp.BleedReduction, patient.Comp))
            return;

        var message = patient.Comp.BleedAmount > 0 ? "cordon-compression-bed-slowed" : "cordon-compression-bed-stopped";
        _popup.PopupEntity(Loc.GetString(message), bed, args.User);
    }

    private bool TryGetPatient(EntityUid bed, out Entity<BloodstreamComponent> patient)
    {
        patient = default;
        if (TerminatingOrDeleted(bed) || EntityManager.IsQueuedForDeletion(bed) || !Transform(bed).Anchored ||
            !TryComp<StrapComponent>(bed, out var strap) || !strap.Enabled || strap.BuckledEntities.Count != 1)
            return false;

        foreach (var target in strap.BuckledEntities)
        {
            if (TerminatingOrDeleted(target) || EntityManager.IsQueuedForDeletion(target) ||
                !TryComp<BuckleComponent>(target, out var buckle) || buckle.BuckledTo != bed ||
                !TryComp<MobStateComponent>(target, out var mob) || mob.CurrentState is not (MobState.Alive or MobState.Critical) ||
                !TryComp<DamageableComponent>(target, out var damageable) || damageable.DamageContainerID?.Id != "Biological" ||
                !TryComp<BloodstreamComponent>(target, out var blood) || blood.BleedAmount <= 0)
                continue;

            patient = (target, blood);
            return true;
        }

        return false;
    }
}
