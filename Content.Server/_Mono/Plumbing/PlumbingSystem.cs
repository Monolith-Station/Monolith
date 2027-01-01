using Content.Server.Fluids.EntitySystems;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.Power.EntitySystems;
using Content.Shared._Mono.Plumbing;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Fluids.Components;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Tag;
using Content.Shared.UserInterface;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using SharedAppearanceSystem = Robust.Shared.GameObjects.SharedAppearanceSystem;

namespace Content.Server._Mono.Plumbing;

public sealed partial class PlumbingSystem : EntitySystem
{
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private PowerReceiverSystem _power = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private TagSystem _tags = default!;
    [Dependency] private PuddleSystem _puddles = default!;

    private List<Entity<PlumbingDeviceComponent>> _devices = new();
    private int _cursor;
    private int _remaining;
    private HashSet<EntityUid> _beakerUpdates = new();
    private HashSet<EntityUid> _uiUpdates = new();
    private TimeSpan _nextScan;
    private const int MaxDevicesPerFrame = 64;

    public override void Initialize()
    {
        base.Initialize();
        UpdatesAfter.Add(typeof(NodeGroupSystem));
        _outlets = GetEntityQuery<PlumbingOutletComponent>();
        SubscribeLocalEvent<PlumbingDeviceComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<PlumbingDeviceComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<PlumbingDeviceComponent, AnchorStateChangedEvent>(OnAnchor);
        SubscribeLocalEvent<PlumbingDeviceComponent, SolutionContainerChangedEvent>(OnSolutionChanged);
        SubscribeLocalEvent<PlungeableComponent, InteractUsingEvent>(OnPlunge);
        SubscribeLocalEvent<PlumbingSynthesizerComponent, ContainerIsInsertingAttemptEvent>(OnSynthesizerInsert);
        InitializeControls();
        InitializeDispenser();
    }

    private void OnSynthesizerInsert(Entity<PlumbingSynthesizerComponent> ent, ref ContainerIsInsertingAttemptEvent args)
    {
        if (EntityManager.IsQueuedForDeletion(ent))
            args.Cancel();
    }

    private void OnStartup(Entity<PlumbingDeviceComponent> ent, ref ComponentStartup args)
    {
        ent.Comp.ScheduleIndex = _devices.Count;
        _devices.Add(ent);
    }

    private void OnShutdown(Entity<PlumbingDeviceComponent> ent, ref ComponentShutdown args)
    {
        var index = ent.Comp.ScheduleIndex;
        if (index < 0)
            return;
        _devices.RemoveSwap(index);
        if (index < _devices.Count)
            _devices[index].Comp.ScheduleIndex = index;
        ent.Comp.ScheduleIndex = -1;
        _remaining = Math.Min(_remaining, _devices.Count);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        if (_remaining == 0 && now >= _nextScan)
        {
            _nextScan = now + TimeSpan.FromMilliseconds(200);
            _remaining = _devices.Count;
            _cursor++;
        }

        for (var i = 0; i < MaxDevicesPerFrame && _remaining > 0; i++)
        {
            _remaining--;
            _cursor %= _devices.Count;
            var ent = _devices[_cursor++];
            if (ent.Comp.NextUpdate > now || EntityManager.IsQueuedForDeletion(ent) || Paused(ent) || !Transform(ent).Anchored)
                continue;

            ent.Comp.NextUpdate = now + ent.Comp.UpdateInterval;
            ProcessDevice(ent);
        }

        foreach (var uid in _beakerUpdates)
        {
            if (!TerminatingOrDeleted(uid))
            {
                var ev = new PlumbingBeakerChangedEvent();
                RaiseLocalEvent(uid, ref ev);
            }
        }
        _beakerUpdates.Clear();
        if (_containerUpdates.Count != 0)
            UpdateDispenserContainers();
        foreach (var uid in _uiUpdates)
        {
            if (!TerminatingOrDeleted(uid))
                UpdateUi(uid);
        }
        _uiUpdates.Clear();
    }

    private void ProcessDevice(Entity<PlumbingDeviceComponent> ent)
    {
        var uid = ent.Owner;
        if (TryComp<PlumbingSynthesizerComponent>(uid, out var synth))
        {
            Synthesize(ent, synth);
            return;
        }

        if (!_power.IsPowered(uid))
        {
            SetRunning(uid, false);
            return;
        }

        if (TryComp<PlumbingReactorComponent>(uid, out var reactor))
        {
            SetRunning(uid, React(ent, reactor));
            return;
        }

        if (TryComp<PlumbingPillPressComponent>(uid, out var press))
        {
            SetRunning(uid, Press(ent, press));
            return;
        }

        if (TryComp<PlumbingInletComponent>(uid, out var inlet))
            FillInlets(uid, inlet, ent.Comp.TransferAmount);
    }

    private void SetRunning(EntityUid uid, bool running)
    {
        if (!TerminatingOrDeleted(uid))
            _appearance.SetData(uid, PlumbingVisuals.Running, running);
    }

    private void OnAnchor(Entity<PlumbingDeviceComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (!args.Anchored)
            SetRunning(ent, false);
    }

    private void OnSolutionChanged(Entity<PlumbingDeviceComponent> ent, ref SolutionContainerChangedEvent args)
    {
        if (TryComp<PlumbingReactorComponent>(ent, out var reactor) && args.SolutionId == reactor.BufferSolutionName)
            reactor.Stalled = false;
        if (!HasComp<PlumbingFilterComponent>(ent))
            QueueUi(ent);
    }

    private void QueueUi(EntityUid uid)
    {
        if (TryComp<ActivatableUIComponent>(uid, out var activatable) &&
            activatable.Key is PlumbingFilterUiKey or PlumbingReactorUiKey or PlumbingPillPressUiKey or PlumbingSynthesizerUiKey or PlumbingSmartDispenserUiKey &&
            _ui.IsUiOpen(uid, activatable.Key))
            _uiUpdates.Add(uid);
    }

    private void OnPlunge(Entity<PlungeableComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !_tags.HasTag(args.Used, DrainComponent.PlungerTag) ||
            !TryComp<SolutionContainerManagerComponent>(ent, out var manager))
            return;

        args.Handled = true;
        var total = FixedPoint2.Zero;
        var coords = Transform(ent).Coordinates;
        foreach (var (_, soln) in _solutions.EnumerateSolutions((ent.Owner, manager)))
        {
            var volume = soln.Comp.Solution.Volume;
            if (volume <= 0)
                continue;

            var spilled = _solutions.SplitSolution(soln, volume);
            _puddles.TrySpillAt(coords, spilled, out _);
            total += volume;
        }

        if (total > 0)
            _audio.PlayPvs(ent.Comp.DrainSound, ent.Owner);
        var message = total > 0 ? Loc.GetString("plumbing-drain-success", ("amount", total)) : Loc.GetString("plumbing-drain-empty");
        _popup.PopupEntity(message, ent, args.User);
    }
}
