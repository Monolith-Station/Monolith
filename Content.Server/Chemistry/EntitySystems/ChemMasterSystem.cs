// Mono Start
using Content.Server._Mono.Plumbing;
using Content.Shared._Mono.Plumbing;
// Mono End
using Content.Server.Chemistry.Components;
using Content.Server.Labels;
using Content.Server.Popups;
using Content.Server.Storage.EntitySystems;
using Content.Shared.Administration.Logs;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Database;
using Content.Shared.FixedPoint;
using Content.Shared.Storage;
using JetBrains.Annotations;
using Robust.Server.Audio;
using Robust.Server.GameObjects;
using Robust.Shared.Audio;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Content.Server.Chemistry.EntitySystems
{

    /// <summary>
    /// Contains all the server-side logic for ChemMasters.
    /// <seealso cref="ChemMasterComponent"/>
    /// </summary>
    [UsedImplicitly]
    public sealed partial class ChemMasterSystem : EntitySystem
    {
        [Dependency] private PopupSystem _popupSystem = default!;
        [Dependency] private AudioSystem _audioSystem = default!;
        [Dependency] private SharedAppearanceSystem _appearanceSystem = default!; // Frontier
        [Dependency] private SharedSolutionContainerSystem _solutionContainerSystem = default!;
        [Dependency] private ItemSlotsSystem _itemSlotsSystem = default!;
        [Dependency] private UserInterfaceSystem _userInterfaceSystem = default!;
        [Dependency] private StorageSystem _storageSystem = default!;
        [Dependency] private LabelSystem _labelSystem = default!;
        [Dependency] private ISharedAdminLogManager _adminLogger = default!;
        // Mono
        [Dependency] private PlumbingSystem _plumbing = default!;

        private static readonly EntProtoId PillPrototypeId = "Pill";

        public override void Initialize()
        {
            base.Initialize();

            SubscribeLocalEvent<ChemMasterComponent, ComponentStartup>(SubscribeUpdateUiState);
            SubscribeLocalEvent<ChemMasterComponent, SolutionContainerChangedEvent>(SubscribeUpdateUiState);
            SubscribeLocalEvent<ChemMasterComponent, EntInsertedIntoContainerMessage>(SubscribeUpdateUiState);
            SubscribeLocalEvent<ChemMasterComponent, EntRemovedFromContainerMessage>(SubscribeUpdateUiState);
            SubscribeLocalEvent<ChemMasterComponent, BoundUIOpenedEvent>(SubscribeUpdateUiState);
            // Mono Start
            SubscribeLocalEvent<ChemMasterComponent, PlumbingBeakerChangedEvent>(SubscribeUpdateUiState);
            Subs.BuiEvents<ChemMasterComponent>(ChemMasterUiKey.Key, subs => subs.Event<PlumbingToggleValveMessage>(OnToggleValve));
            // Mono End

            SubscribeLocalEvent<ChemMasterComponent, ChemMasterSetModeMessage>(OnSetModeMessage);
            SubscribeLocalEvent<ChemMasterComponent, ChemMasterSortingTypeCycleMessage>(OnCycleSortingTypeMessage);
            SubscribeLocalEvent<ChemMasterComponent, ChemMasterSetPillTypeMessage>(OnSetPillTypeMessage);
            SubscribeLocalEvent<ChemMasterComponent, ChemMasterReagentAmountButtonMessage>(OnReagentButtonMessage);
            SubscribeLocalEvent<ChemMasterComponent, ChemMasterCreatePillsMessage>(OnCreatePillsMessage);
            SubscribeLocalEvent<ChemMasterComponent, ChemMasterOutputToBottleMessage>(OnOutputToBottleMessage);
            SubscribeLocalEvent<ChemMasterComponent, ChemMasterOutputDrawSourceMessage>(OnSetDrawSourceMessage);
        }

        // Mono
        private void OnToggleValve(Entity<ChemMasterComponent> ent, ref PlumbingToggleValveMessage message)
        {
            if (!TryComp<PlumbingOutletComponent>(ent, out var outlet) || outlet.ContainerSlotId != SharedChemMaster.InputSlotName)
                return;

            outlet.Enabled = !outlet.Enabled;
            UpdateUiState(ent);
            ClickSound(ent);
        }

        private void SubscribeUpdateUiState<T>(Entity<ChemMasterComponent> ent, ref T ev)
        {
            UpdateUiState(ent);
        }

        // Mono
        private void UpdateUiState(Entity<ChemMasterComponent> ent)
        {
            var (owner, chemMaster) = ent;
            if (!_solutionContainerSystem.TryGetSolution(owner, SharedChemMaster.BufferSolutionName, out _, out var bufferSolution))
                return;
            var inputContainer = _itemSlotsSystem.GetItemOrNull(owner, SharedChemMaster.InputSlotName);
            _appearanceSystem.SetData(owner, ChemMasterVisualState.BeakerInserted, inputContainer.HasValue); // Frontier
            if (!_userInterfaceSystem.IsUiOpen(owner, ChemMasterUiKey.Key))
                return;
            var outputContainer = _itemSlotsSystem.GetItemOrNull(owner, SharedChemMaster.OutputSlotName);

            var bufferReagents = bufferSolution.Contents;
            var bufferCurrentVolume = bufferSolution.Volume;

            var state = new ChemMasterBoundUserInterfaceState(
                chemMaster.Mode, chemMaster.SortingType, BuildInputContainerInfo(inputContainer), BuildOutputContainerInfo(outputContainer),
                bufferReagents, bufferCurrentVolume, chemMaster.PillType, chemMaster.PillDosageLimit, chemMaster.DrawSource)
            {
                ValveOpen = CompOrNull<PlumbingOutletComponent>(owner)?.Enabled,
                BufferCapacity = bufferSolution.MaxVolume,
            };

            _userInterfaceSystem.SetUiState(owner, ChemMasterUiKey.Key, state);
        }

        private void OnSetModeMessage(Entity<ChemMasterComponent> chemMaster, ref ChemMasterSetModeMessage message)
        {
            // Ensure the mode is valid, either Transfer or Discard.
            if (!Enum.IsDefined(typeof(ChemMasterMode), message.ChemMasterMode))
                return;

            chemMaster.Comp.Mode = message.ChemMasterMode;
            UpdateUiState(chemMaster);
            ClickSound(chemMaster);
        }

        private void OnCycleSortingTypeMessage(Entity<ChemMasterComponent> chemMaster, ref ChemMasterSortingTypeCycleMessage message)
        {
            chemMaster.Comp.SortingType++;
            if (chemMaster.Comp.SortingType > ChemMasterSortingType.Latest)
                chemMaster.Comp.SortingType = ChemMasterSortingType.None;
            UpdateUiState(chemMaster);
            ClickSound(chemMaster);
        }

        private void OnSetPillTypeMessage(Entity<ChemMasterComponent> chemMaster, ref ChemMasterSetPillTypeMessage message)
        {
            // Ensure valid pill type. There are 20 pills selectable, 0-19.
            if (message.PillType > SharedChemMaster.PillTypes - 1)
                return;

            chemMaster.Comp.PillType = message.PillType;
            UpdateUiState(chemMaster);
            ClickSound(chemMaster);
        }

        private void OnReagentButtonMessage(Entity<ChemMasterComponent> chemMaster, ref ChemMasterReagentAmountButtonMessage message)
        {
            // Ensure the amount corresponds to one of the reagent amount buttons.
            if (!Enum.IsDefined(typeof(ChemMasterReagentAmount), message.Amount))
                return;

            switch (chemMaster.Comp.Mode)
            {
                case ChemMasterMode.Transfer:
                    TransferReagents(chemMaster, message.ReagentId, message.Amount.GetFixedPoint(), message.FromBuffer);
                    break;
                case ChemMasterMode.Discard:
                    DiscardReagents(chemMaster, message.ReagentId, message.Amount.GetFixedPoint(), message.FromBuffer);
                    break;
                default:
                    // Invalid mode.
                    return;
            }

            ClickSound(chemMaster);
        }

       private void OnSetDrawSourceMessage(Entity<ChemMasterComponent> chemMaster, ref ChemMasterOutputDrawSourceMessage message)
        {
            //Ensure draw source is valid, either from the internal buffer or the inserted beaker
            if (!Enum.IsDefined(message.DrawSource))
                return;

            chemMaster.Comp.DrawSource = message.DrawSource;
            UpdateUiState(chemMaster);
            ClickSound(chemMaster);
        }

        public void TransferReagents(Entity<ChemMasterComponent> chemMaster, ReagentId id, FixedPoint2 amount, bool fromBuffer) // KS14 - Make it public for Packets
        {
            var container = _itemSlotsSystem.GetItemOrNull(chemMaster, SharedChemMaster.InputSlotName);
            if (container is null ||
                !_solutionContainerSystem.TryGetFitsInDispenser(container.Value, out var containerSoln, out var containerSolution) ||
                !_solutionContainerSystem.TryGetSolution(chemMaster.Owner, SharedChemMaster.BufferSolutionName, out var buffer, out var bufferSolution))
            {
                return;
            }

            var source = fromBuffer ? bufferSolution : containerSolution;
            var destination = fromBuffer ? containerSolution : bufferSolution;
            foreach (var entry in source.Contents)
            {
                if (entry.Reagent != id)
                    continue;

                if (_plumbing.MoveExact(source, destination, entry.Reagent, amount, preserveOrder: fromBuffer) > 0)
                {
                    _solutionContainerSystem.UpdateChemicals(containerSoln.Value);
                    _solutionContainerSystem.UpdateChemicals(buffer.Value);
                    UpdateUiState(chemMaster);
                }
                return;
            }
        }

        public void DiscardReagents(Entity<ChemMasterComponent> chemMaster, ReagentId id, FixedPoint2 amount, bool fromBuffer) // KS14 - Make it public for Packets
        {
            if (fromBuffer)
            {
                if (_solutionContainerSystem.TryGetSolution(chemMaster.Owner, SharedChemMaster.BufferSolutionName, out _, out var bufferSolution))
                    bufferSolution.RemoveReagent(id, amount, preserveOrder: true);
                else
                    return;
            }
            else
            {
                var container = _itemSlotsSystem.GetItemOrNull(chemMaster, SharedChemMaster.InputSlotName);
                if (container is not null &&
                    _solutionContainerSystem.TryGetFitsInDispenser(container.Value, out var containerSolution, out _))
                {
                    _solutionContainerSystem.RemoveReagent(containerSolution.Value, id, amount);
                }
                else
                    return;
            }

            UpdateUiState(chemMaster); // Mono
        }

        // Mono
        private void OnCreatePillsMessage(Entity<ChemMasterComponent> chemMaster, ref ChemMasterCreatePillsMessage message)
        {
            var user = message.Actor;
            var maybeContainer = _itemSlotsSystem.GetItemOrNull(chemMaster, SharedChemMaster.OutputSlotName);
            if (maybeContainer is not { Valid: true } container || EntityManager.IsQueuedForDeletion(container)
                || !TryComp(container, out StorageComponent? storage))
            {
                return; // output can't fit pills
            }

            // Ensure the number is valid.
            if (message.Number == 0)
                return;

            var remaining = storage.Grid.GetArea() - _storageSystem.GetCumulativeItemAreas((container, storage));
            if (message.Number > remaining)
            {
                _popupSystem.PopupCursor(Loc.GetString("comp-storage-insufficient-capacity"), user);
                return;
            }

            // Ensure the amount is valid.
            if (message.Dosage == 0 || message.Dosage > chemMaster.Comp.PillDosageLimit)
                return;

            // Ensure label length is within the character limit.
            if (message.Label?.Length > SharedChemMaster.LabelMaxLength)
                return;

            var total = (long) message.Dosage * message.Number;
            if (total > FixedPoint2.MaxValue.Int())
                return;

            var needed = FixedPoint2.New((int) total);
            if (!TryGetDrawSource(chemMaster, needed, user, out var source))
                return;

            var dosage = FixedPoint2.New((int) message.Dosage);
            var pills = new (EntityUid Item, Entity<SolutionComponent> Solution)[message.Number];
            if (!TryReservePills((container, storage), user, dosage, pills))
            {
                _popupSystem.PopupCursor(Loc.GetString("comp-storage-invalid-container"), user);
                return;
            }

            var withdrawal = _solutionContainerSystem.SplitSolution(source.Value, needed);
            foreach (var (item, itemSolution) in pills)
            {
                _solutionContainerSystem.ForceAddSolution(itemSolution, withdrawal.SplitSolution(dosage));
                var label = message.Label ?? SharedChemMaster.GenerateLabel(itemSolution.Comp.Solution.Contents, ProtoMan);
                _labelSystem.Label(item, label);

                var pill = EnsureComp<PillComponent>(item);
                pill.PillType = chemMaster.Comp.PillType;
                Dirty(item, pill);

                // Log pill creation by a user
                _adminLogger.Add(LogType.Action, LogImpact.Low,
                    $"{ToPrettyString(user):user} printed {ToPrettyString(item):pill} {SharedSolutionContainerSystem.ToPrettyString(itemSolution.Comp.Solution)}");
            }

            _labelSystem.Label(container, message.Label ?? GetCanisterLabel(storage));
            UpdateUiState(chemMaster);
            ClickSound(chemMaster);
        }

        // Mono
        private void OnOutputToBottleMessage(Entity<ChemMasterComponent> chemMaster, ref ChemMasterOutputToBottleMessage message)
        {
            var user = message.Actor;
            var maybeContainer = _itemSlotsSystem.GetItemOrNull(chemMaster, SharedChemMaster.OutputSlotName);
            if (maybeContainer is not { Valid: true } container
                || !_solutionContainerSystem.TryGetSolution(container, SharedChemMaster.BottleSolutionName, out var soln, out var solution))
            {
                return; // output can't fit reagents
            }

            // Ensure the amount is valid.
            if (message.Dosage == 0 || message.Dosage > solution.AvailableVolume)
                return;

            // Ensure label length is within the character limit.
            if (message.Label?.Length > SharedChemMaster.LabelMaxLength)
                return;

            if (!TryGetDrawSource(chemMaster, message.Dosage, user, out var source))
                return;

            var withdrawal = _solutionContainerSystem.SplitSolution(source.Value, message.Dosage);
            _solutionContainerSystem.TryAddSolution(soln.Value, withdrawal);
            _labelSystem.Label(container, message.Label ?? SharedChemMaster.GenerateLabel(solution.Contents, ProtoMan));

            // Log bottle creation by a user
            _adminLogger.Add(LogType.Action, LogImpact.Low,
                $"{ToPrettyString(user):user} bottled {ToPrettyString(container):bottle} {SharedSolutionContainerSystem.ToPrettyString(solution)}");

            UpdateUiState(chemMaster);
            ClickSound(chemMaster);
        }

        // Mono
        private bool TryGetDrawSource(
            Entity<ChemMasterComponent> chemMaster,
            FixedPoint2 neededVolume,
            EntityUid? user,
            [NotNullWhen(true)] out Entity<SolutionComponent>? source)
        {
            source = null;
            Solution? solution;

            switch (chemMaster.Comp.DrawSource)
            {
                case ChemMasterDrawSource.Internal:
                    if (!_solutionContainerSystem.TryGetSolution(chemMaster.Owner, SharedChemMaster.BufferSolutionName, out source, out solution))
                        return false;

                    if (solution.Volume == 0)
                    {
                        if (user is { } uid)
                            _popupSystem.PopupCursor(Loc.GetString("chem-master-window-buffer-empty-text"), uid);

                        return false;
                    }
                    if (neededVolume > solution.Volume)
                    {
                        if (user is { } uid)
                            _popupSystem.PopupCursor(Loc.GetString("chem-master-window-buffer-low-text"), uid);

                        return false;
                    }

                    break;

                case ChemMasterDrawSource.External:
                    if (_itemSlotsSystem.GetItemOrNull(chemMaster, SharedChemMaster.InputSlotName) is not {} container)
                    {
                        if (user.HasValue)
                            _popupSystem.PopupCursor(Loc.GetString("chem-master-window-no-beaker-text"), user.Value);
                        return false;
                    }

                    if (!_solutionContainerSystem.TryGetFitsInDispenser(container, out source, out solution))
                        return false;

                    if (solution.Volume == 0)
                    {
                        if (user is { } uid)
                            _popupSystem.PopupCursor(Loc.GetString("chem-master-window-beaker-empty-text"), uid);

                        return false;
                    }
                    if (neededVolume > solution.Volume)
                    {
                        if (user is { } uid)
                            _popupSystem.PopupCursor(Loc.GetString("chem-master-window-beaker-low-text"), uid);

                        return false;
                    }

                    break;

                default:
                    return false;
            }

            return true;
        }

        private void ClickSound(Entity<ChemMasterComponent> chemMaster)
        {
            _audioSystem.PlayPvs(chemMaster.Comp.ClickSound, chemMaster, AudioParams.Default.WithVolume(-2f));
        }

        private ContainerInfo? BuildInputContainerInfo(EntityUid? container)
        {
            if (container is not { Valid: true })
                return null;

            if (!TryComp(container, out FitsInDispenserComponent? fits)
                || !_solutionContainerSystem.TryGetSolution(container.Value, fits.Solution, out _, out var solution))
            {
                return null;
            }

            return BuildContainerInfo(Name(container.Value), solution);
        }

        private ContainerInfo? BuildOutputContainerInfo(EntityUid? container)
        {
            if (container is not { Valid: true })
                return null;

            var name = Name(container.Value);
            {
                if (_solutionContainerSystem.TryGetSolution(
                        container.Value, SharedChemMaster.BottleSolutionName, out _, out var solution))
                {
                    return BuildContainerInfo(name, solution);
                }
            }

            if (!TryComp(container, out StorageComponent? storage))
                return null;

            var pills = storage.Container.ContainedEntities.Select((Func<EntityUid, (string, FixedPoint2 quantity)>) (pill =>
            {
                _solutionContainerSystem.TryGetSolution(pill, SharedChemMaster.PillSolutionName, out _, out var solution);
                var quantity = solution?.Volume ?? FixedPoint2.Zero;
                return (Name(pill), quantity);
            })).ToList();

            return new ContainerInfo(name, _storageSystem.GetCumulativeItemAreas((container.Value, storage)), storage.Grid.GetArea())
            {
                Entities = pills
            };
        }

        private static ContainerInfo BuildContainerInfo(string name, Solution solution)
        {
            return new ContainerInfo(name, solution.Volume, solution.MaxVolume)
            {
                Reagents = solution.Contents
            };
        }
    }
}
