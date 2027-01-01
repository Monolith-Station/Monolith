using Content.Server.EntityEffects.Effects;
using Content.Server.Power.EntitySystems;
using Content.Server.PowerCell;
using Content.Shared._Mono.Plumbing;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reaction;
using Content.Shared.FixedPoint;
using Content.Shared.Item;
using Content.Shared.NodeContainer;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.Plumbing;

public sealed partial class PlumbingSystem
{
    [Dependency] private ChemicalReactionSystem _reactions = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private BatterySystem _batteries = default!;
    [Dependency] private PowerCellSystem _powerCell = default!;

    private HashSet<EntityUid> _onTile = new();

    private int OutputSpace(EntityUid uid, EntityCoordinates coordinates, int limit, bool dosesOnly)
    {
        var xform = Transform(uid);
        if (!TryComp<MapGridComponent>(xform.GridUid, out var grid))
            return 0;

        _onTile.Clear();
        var tile = _map.TileIndicesFor(xform.GridUid.Value, grid, coordinates);
        _lookup.GetLocalEntitiesIntersecting(xform.GridUid.Value, tile, _onTile, -0.05f, LookupFlags.Uncontained, grid);
        foreach (var entity in _onTile)
        {
            if (dosesOnly ? !HasComp<PillComponent>(entity) && !HasComp<PlumbingPatchComponent>(entity) : !HasComp<ItemComponent>(entity))
                continue;
            if (--limit <= 0)
                break;
        }
        return Math.Max(limit, 0);
    }

    private void OnReactorAttempt(Entity<PlumbingReactorComponent> ent, ref SolutionRelayEvent<ReactionAttemptEvent> args)
    {
        var reaction = args.Event.Reaction;
        var entities = 0;
        foreach (var effect in reaction.Effects)
        {
            if (effect is CreateEntityReactionEffect spawn)
                entities += (int)spawn.Number;
        }
        if (entities == 0)
            return;

        var units = OutputSpace(ent.Owner, Transform(ent).Coordinates, ent.Comp.OutputLimit, false) / entities;
        ent.Comp.OutputBlocked |= units == 0;
        args.Event.MaxUnits = FixedPoint2.Min(args.Event.MaxUnits ?? FixedPoint2.MaxValue, units);
    }

    private bool React(Entity<PlumbingDeviceComponent> ent, PlumbingReactorComponent reactor)
    {
        if (!reactor.Enabled || (reactor.ReagentTargets.Count == 0 && reactor.ReactionInputs.Count == 0) ||
            !_solutions.TryGetSolution(ent.Owner, reactor.BufferSolutionName, out var bufferEntity, out var buffer) ||
            !_solutions.TryGetSolution(ent.Owner, reactor.OutputSolutionName, out var outputEntity, out var output) ||
            output.AvailableVolume <= 0)
            return false;

        if (reactor.ReactionInputs.Count > 0)
            return DrainProducts(reactor, bufferEntity.Value, outputEntity.Value);

        if (reactor.Stalled || !TryComp<NodeContainerComponent>(ent, out var nodes))
            return false;

        foreach (var (id, target) in reactor.ReagentTargets)
        {
            if (buffer.GetTotalPrototypeQuantity(id) < target)
                return Pull(ent, nodes, reactor.InletName, bufferEntity.Value, ent.Comp.TransferAmount, reactor) > 0;
        }

        var delta = reactor.TargetTemperature - buffer.Temperature;
        if (MathF.Abs(delta) > reactor.TemperatureTolerance)
        {
            var power = reactor.HeatTransferPower * (float) ent.Comp.UpdateInterval.TotalSeconds;
            var energy = Math.Clamp(delta * buffer.GetHeatCapacity(_prototypes), -power, power);
            if (energy == 0)
                return false;
            _solutions.AddThermalEnergy(bufferEntity.Value, energy);
            if (MathF.Abs(reactor.TargetTemperature - buffer.Temperature) > reactor.TemperatureTolerance)
                return true;
        }

        reactor.OutputBlocked = false;
        reactor.ReactionInputs.AddRange(buffer.Contents);
        if (!_reactions.FullyReactSolution(bufferEntity.Value))
        {
            reactor.ReactionInputs.Clear();
            reactor.Stalled = !reactor.OutputBlocked;
            return false;
        }

        if (EntityManager.IsQueuedForDeletion(ent) || TerminatingOrDeleted(bufferEntity.Value) || TerminatingOrDeleted(outputEntity.Value))
            return false;

        if (!DrainProducts(reactor, bufferEntity.Value, outputEntity.Value))
            _solutions.UpdateChemicals(bufferEntity.Value, false);
        return false;
    }

    private bool DrainProducts(PlumbingReactorComponent reactor, Entity<SolutionComponent> buffer, Entity<SolutionComponent> output)
    {
        var source = buffer.Comp.Solution;
        var target = output.Comp.Solution;
        var before = target.Volume;
        var pending = false;
        for (var i = source.Contents.Count - 1; i >= 0; i--)
        {
            var entry = source.Contents[i];
            var product = ReactorProductAmount(reactor, entry);
            if (product > 0 && MoveExact(source, target, entry.Reagent, product) < product)
            {
                pending = true;
                break;
            }
        }

        if (!pending)
            reactor.ReactionInputs.Clear();

        if (before == target.Volume)
            return false;

        _solutions.UpdateChemicals(buffer, false);
        _solutions.UpdateChemicals(output);
        return true;
    }

    private bool Press(Entity<PlumbingDeviceComponent> ent, PlumbingPillPressComponent press)
    {
        if (!press.Enabled || press.Dosage == 0 || !Enum.IsDefined(press.OutputMode) ||
            !_solutions.TryGetSolution(ent.Owner, press.BufferSolutionName, out var bufferEntity, out var buffer) ||
            press.Dosage > buffer.MaxVolume.Int())
            return false;

        var dose = FixedPoint2.New((int)press.Dosage);
        PressPortion first;
        PressPortion? second = null;
        if (press.MixingEnabled)
        {
            if (!TryGetPressMix(ent, press, press.Dosage, press.InletRatioEast, out var east, out var west))
                return false;

            if ((east.Missing > 0 || west.Missing > 0) && TryComp<NodeContainerComponent>(ent, out var nodes))
            {
                var remaining = ent.Comp.TransferAmount;
                if (east.Missing > 0)
                    remaining -= Pull(ent, nodes, press.InletEastNodeName, east.Source, FixedPoint2.Min(remaining, east.Missing));
                if (west.Missing > 0 && remaining > 0)
                    Pull(ent, nodes, press.InletWestNodeName, west.Source, FixedPoint2.Min(remaining, west.Missing));
            }
            first = east;
            second = west;
        }
        else
        {
            first = new PressPortion(bufferEntity.Value, dose);
            if (first.Missing > 0 && TryComp<PlumbingInletComponent>(ent, out var inlet) && inlet.SolutionName == press.BufferSolutionName)
                FillInlets(ent, inlet, FixedPoint2.Min(ent.Comp.TransferAmount, first.Missing));
        }

        if (first.Missing > 0 || second?.Missing > 0)
            return false;

        var spawnAt = Transform(ent).Coordinates.Offset(press.OutputOffset);
        if (OutputSpace(ent, spawnAt, press.OutputLimit, true) <= 0)
            return false;

        var isPill = press.OutputMode == PillPressOutputMode.Pill;
        var item = SpawnAtPosition(isPill ? press.Pill : press.Patch, spawnAt);
        var name = isPill ? SharedChemMaster.PillSolutionName : PlumbingPatchComponent.SolutionName;
        if (!_solutions.TryGetSolution(item, name, out var target, out var solution) || solution.Volume != 0 || solution.AvailableVolume < dose)
        {
            QueueDel(item);
            return false;
        }

        if (isPill && TryComp<PillComponent>(item, out var pill) && pill.PillType != press.PillType)
        {
            pill.PillType = press.PillType;
            Dirty(item, pill);
        }
        AddPressPortion(solution, first);
        if (second is { } side)
            AddPressPortion(solution, side);
        _solutions.UpdateChemicals(target.Value);
        return true;
    }

    private record struct PressPortion(Entity<SolutionComponent> Source, FixedPoint2 Amount)
    {
        public FixedPoint2 Missing => Amount - Source.Comp.Solution.Volume;
    }

    private bool TryGetPressMix(EntityUid uid, PlumbingPillPressComponent press, uint dosage, float ratio,
        out PressPortion east, out PressPortion west)
    {
        east = west = default;
        if (!float.IsFinite(ratio) || ratio is < 0 or > 100 ||
            press.BufferSolutionName == press.StagingEastSolutionName || press.BufferSolutionName == press.StagingWestSolutionName ||
            !_solutions.TryGetSolution(uid, press.StagingEastSolutionName, out var eastEntity, out var eastStock) ||
            !_solutions.TryGetSolution(uid, press.StagingWestSolutionName, out var westEntity, out var westStock) || eastStock == westStock)
            return false;

        var (eastAmount, westAmount) = SharedPlumbingPillPress.SplitDose(dosage, ratio);
        east = new PressPortion(eastEntity.Value, eastAmount);
        west = new PressPortion(westEntity.Value, westAmount);
        return east.Amount <= eastStock.MaxVolume && west.Amount <= westStock.MaxVolume;
    }

    private void AddPressPortion(Solution destination, PressPortion portion)
    {
        if (portion.Amount == 0)
            return;

        var stock = portion.Source.Comp.Solution;
        if (stock.Volume == portion.Amount)
        {
            destination.AddSolution(stock, _prototypes);
            _solutions.RemoveAllSolution(portion.Source);
        }
        else
            destination.AddSolution(_solutions.SplitSolution(portion.Source, portion.Amount), _prototypes);
    }

    private void Synthesize(Entity<PlumbingDeviceComponent> ent, PlumbingSynthesizerComponent synth)
    {
        if (!_powerCell.TryGetBatteryFromSlot(ent, out var cellUid, out var cell) || EntityManager.IsQueuedForDeletion(cellUid.Value) ||
            !_solutions.TryGetSolution(ent.Owner, synth.BufferSolutionName, out var bufferEntity, out var buffer))
        {
            if (synth.DisplayCharge != -1)
            {
                synth.DisplayCharge = -1;
                SetRunning(ent, false);
                QueueUi(ent);
            }
            return;
        }

        if (_power.IsPowered(ent) && cell.CurrentCharge < cell.MaxCharge)
            _batteries.TrySetCharge(cellUid.Value, cell.CurrentCharge + synth.ChargeRate * (float)ent.Comp.UpdateInterval.TotalSeconds, cell);

        if (synth.Enabled && synth.SelectedReagent is { } id && buffer.AvailableVolume > 0 &&
            synth.GeneratableReagents.TryGetValue(id, out var cost) && cost >= 0)
        {
            var amount = FixedPoint2.Min(ent.Comp.TransferAmount, buffer.AvailableVolume);
            if (cost > 0)
                amount = FixedPoint2.Min(amount, FixedPoint2.New((int)(cell.CurrentCharge / cost)));
            if (amount > 0 && (cost == 0 || _powerCell.TryUseCharge(ent, cost * amount.Float())))
                _solutions.TryAddReagent(bufferEntity.Value, id, amount);
        }

        SetRunning(ent, synth.Enabled && synth.SelectedReagent is { } selected && buffer.GetTotalPrototypeQuantity(selected) > 0);
        var percent = cell.MaxCharge > 0 ? (int)(100 * cell.CurrentCharge / cell.MaxCharge) : 0;
        if (percent == synth.DisplayCharge)
            return;
        synth.DisplayCharge = percent;
        QueueUi(ent);
    }
}
