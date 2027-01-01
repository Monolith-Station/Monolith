using System.Numerics;
using Content.Client.Shuttles.UI;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Shipyard;

internal sealed record VesselReferenceEntry(VesselPrototype Vessel, string Shipyard, string Size, string Classes, string Engines)
{
    public bool Matches(string filter)
    {
        return Vessel.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               Vessel.ID.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               Shipyard.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               Size.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               Classes.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               Engines.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed record ReferenceEquipment(EntityPrototype Prototype, int Count, List<Vector2> Positions);
internal sealed record ReferenceGroup(string Name, List<ReferenceEquipment> Items);
internal sealed record VesselLoadout(List<ReferenceGroup> Groups, GridDrawData Layout, List<string> Hullmods);
