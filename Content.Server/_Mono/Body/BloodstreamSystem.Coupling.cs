using Content.Server._Mono.Body;
using Content.Shared._Mono.Body;
using Content.Server.Body.Components;
using Content.Shared.FixedPoint;

namespace Content.Server.Body.Systems;

public sealed partial class BloodstreamSystem
{
    public bool TransferCirculatoryFluid(EntityUid donor, EntityUid patient, CirculatoryLinkComponent link)
    {
        if (donor == patient || !TryComp<BloodstreamComponent>(donor, out var from) ||
            !TryComp<BloodstreamComponent>(patient, out var to))
            return false;

        var blood = link.Mode == CirculatoryMode.Blood;
        if (blood && from.BloodReagent != to.BloodReagent)
            return false;
        var fromName = blood ? from.BloodSolutionName : from.ChemicalSolutionName;
        var toName = blood ? to.BloodSolutionName : to.ChemicalSolutionName;
        if (!_solutionContainerSystem.TryGetSolution(donor, fromName, out var source, out var contents) ||
            !_solutionContainerSystem.TryGetSolution(patient, toName, out var destination, out var receiving))
            return false;

        var quantity = blood ? FixedPoint2.Min(link.BloodRate, contents.Volume - from.BloodMaxVolume * link.DonorReserve)
            : FixedPoint2.Min(link.ChemicalRate, contents.Volume);
        quantity = FixedPoint2.Min(quantity, receiving.AvailableVolume);
        if (blood)
            quantity = FixedPoint2.Min(quantity, to.BloodMaxVolume - receiving.Volume);
        if (quantity <= 0)
            return false;

        var transfer = _solutionContainerSystem.SplitSolution(source.Value, quantity);
        if (_solutionContainerSystem.TryAddSolution(destination.Value, transfer))
            return true;
        _solutionContainerSystem.TryAddSolution(source.Value, transfer);
        return false;
    }
}
