using Content.Server.Abilities.Chitinid;
using Content.Server.Body.Components;
using Content.Shared._Mono.Plumbing;
using Content.Shared.Administration.Logs;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Database;
using Content.Shared.DoAfter;
using Content.Shared.FixedPoint;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Popups;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Plumbing;

[RegisterComponent]
public sealed partial class PlumbingPatchComponent : Component
{
    public const string SolutionName = "patch";

    [DataField(required: true)]
    public TimeSpan Delay;

    [DataField(required: true)]
    public TimeSpan Interval;

    [DataField(required: true)]
    public FixedPoint2 Rate;
}

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class AppliedPlumbingPatchComponent : Component
{
    [DataField]
    public Solution Contents = new();

    [DataField]
    public FixedPoint2 Rate;

    [DataField]
    public TimeSpan Interval;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextDose;
}

public sealed partial class PlumbingPatchSystem : EntitySystem
{
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private PlumbingSystem _plumbing = default!;
    [Dependency] private ISharedAdminLogManager _log = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlumbingPatchComponent, UseInHandEvent>(OnUse);
        SubscribeLocalEvent<PlumbingPatchComponent, AfterInteractEvent>(OnApply);
        SubscribeLocalEvent<PlumbingPatchComponent, PlumbingPatchDoAfterEvent>(OnApplied);
    }

    private void OnUse(Entity<PlumbingPatchComponent> ent, ref UseInHandEvent args)
    {
        if (!args.Handled)
            args.Handled = Apply(ent, args.User, args.User);
    }

    private void OnApply(Entity<PlumbingPatchComponent> ent, ref AfterInteractEvent args)
    {
        if (!args.Handled && args.CanReach && args.Target is { } target)
            args.Handled = Apply(ent, args.User, target);
    }

    private bool Apply(Entity<PlumbingPatchComponent> ent, EntityUid user, EntityUid target)
    {
        if (!HasComp<BloodstreamComponent>(target) || HasComp<BlockInjectionComponent>(target) ||
            !_solutions.TryGetInjectableSolution(target, out _, out _))
            return false;

        if (user != target)
            _popup.PopupEntity(Loc.GetString("plumbing-patch-applying", ("user", Identity.Entity(user, EntityManager))), target, target, PopupType.Medium);
        return _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, ent.Comp.Delay, new PlumbingPatchDoAfterEvent(), ent,
            target: target, used: ent) { NeedHand = true, BreakOnMove = true });
    }

    private void OnApplied(Entity<PlumbingPatchComponent> ent, ref PlumbingPatchDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled || args.Target is not { } target || EntityManager.IsQueuedForDeletion(ent) ||
            HasComp<BlockInjectionComponent>(target) || !_solutions.TryGetInjectableSolution(target, out _, out _) ||
            !_solutions.TryGetSolution(ent.Owner, PlumbingPatchComponent.SolutionName, out var source, out var contents) || contents.Volume <= 0)
            return;

        args.Handled = true;
        _log.Add(LogType.Action, LogImpact.Medium, $"{ToPrettyString(args.User):user} applied {ToPrettyString(ent):patch} containing {SharedSolutionContainerSystem.ToPrettyString(contents)} to {ToPrettyString(target):target}");
        var applied = EnsureComp<AppliedPlumbingPatchComponent>(target);
        applied.Contents.AddSolution(_solutions.SplitSolution(source.Value, contents.Volume), null);
        applied.Rate = ent.Comp.Rate;
        applied.Interval = ent.Comp.Interval;
        applied.NextDose = _timing.CurTime + ent.Comp.Interval;
        QueueDel(ent);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<AppliedPlumbingPatchComponent>();
        while (query.MoveNext(out var uid, out var dose))
        {
            if (now < dose.NextDose)
                continue;
            dose.NextDose = now + dose.Interval;
            if (!_solutions.TryGetInjectableSolution(uid, out var target, out var solution) || HasComp<BlockInjectionComponent>(uid))
            {
                RemCompDeferred<AppliedPlumbingPatchComponent>(uid);
                continue;
            }

            var before = solution.Volume;
            for (var i = dose.Contents.Contents.Count - 1; i >= 0 && solution.AvailableVolume > 0; i--)
                _plumbing.MoveExact(dose.Contents, solution, dose.Contents.Contents[i].Reagent, dose.Rate);
            if (solution.Volume != before)
                _solutions.UpdateChemicals(target.Value);
            if (dose.Contents.Volume <= 0)
                RemCompDeferred<AppliedPlumbingPatchComponent>(uid);
        }
    }
}
