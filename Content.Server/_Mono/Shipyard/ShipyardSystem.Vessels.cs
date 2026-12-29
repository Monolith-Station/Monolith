using Content.Server._Mono.Detection;
using Content.Server._Mono.Ships.Systems;
using Content.Server._Mono.Shipyard;
using Content.Server._NF.Station.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.StationEvents.Components;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Maps;
using Content.Shared.Tag;
using Robust.Shared.Player;

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem
{
    [Dependency] private ApplyIFFFlagsToDockedShipsSystem _applyIff = default!;
    [Dependency] private CrewedShuttleSystem _crewedShuttle = default!;
    [Dependency] private ShipyardDirectionSystem _shipDirection = default!;
    [Dependency] private ShuttleConsoleSystem _shuttleConsole = default!;
    [Dependency] private TagSystem _tagSystem = default!;

    public void SetVesselPrototype(EntityUid shuttle, VesselPrototype vessel)
    {
        var component = EnsureComp<VesselComponent>(shuttle);
        component.VesselId = vessel.ID;
        Dirty(shuttle, component);
    }

    public EntityUid? InitializeVesselLaunch(EntityUid shuttle, VesselPrototype vessel, string? companyName, string? stationName = null)
    {
        // Apply company to ship if we found one
        if (!string.IsNullOrEmpty(companyName))
        {
            var shipCompany = EnsureComp<CompanyComponent>(shuttle);
            shipCompany.CompanyName = companyName;
            Dirty(shuttle, shipCompany);
        }

        EntityUid? shuttleStation = null;
        // setting up any stations if we have a matching game map prototype to allow late joins directly onto the vessel
        if (_prototypeManager.TryIndex<GameMapPrototype>(vessel.ID, out var stationProto) &&
            stationProto.Stations.TryGetValue(vessel.ID, out var config))
        {
            shuttleStation = _station.InitializeNewStation(config, [shuttle], stationName);
            var vesselInfo = EnsureComp<ExtraShuttleInformationComponent>(shuttleStation.Value);
            vesselInfo.Vessel = vessel.ID;
        }

        // Add FTLLockComponent to the shuttle with Enabled set to true
        // We need to use the ShuttleConsoleSystem to properly set the Enabled property
        _shuttleConsole.SetFTLLock(shuttle, true);
        return shuttleStation;
    }

    public void ApplyVesselLaunchComponents(EntityUid shuttle, VesselPrototype vessel, EntityUid? launchGrid)
    {
        EntityManager.AddComponents(shuttle, vessel.AddComponents);

        // Ensure cleanup on ship sale
        EnsureComp<LinkedLifecycleGridParentComponent>(shuttle);

        // Mono: if parent grid has ApplyIFFFlagsToDockedShips make sure to apply it to purchased ships too.
        if (TryComp<ApplyIFFFlagsToDockedShipsComponent>(launchGrid, out var applyIffComp))
            _applyIff.ApplyFlags(shuttle, applyIffComp, true);
        // Mono end

        EnsureComp<TagComponent>(shuttle);
        _tagSystem.TryAddTags(shuttle, vessel.Tags);

        if (_crewedShuttle.RequiresCrew(shuttle))
            EnsureComp<CrewedShuttleComponent>(shuttle);
    }

    public void CompleteVesselLaunch(EntityUid shuttle, EntityUid player)
    {
        // Register ship ownership for auto-deletion when owner is offline too long
        // We need to get the player's session from their entity
        if (TryComp<ActorComponent>(player, out var actor))
            _shipOwnership.RegisterShipOwnership(shuttle, actor.PlayerSession);

        _shipDirection.SendShipDirectionMessage(player, shuttle);

        var purchaseEv = new ShipyardShuttlePurchaseEvent(shuttle, player); // Mono: half of this shit could be an event.
        RaiseLocalEvent(shuttle, purchaseEv, broadcast: true);
    }
}
