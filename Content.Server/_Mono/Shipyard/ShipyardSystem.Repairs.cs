using System.Linq;
using Content.Server._Mono.FireControl;
using Content.Server._Mono.ShipRepair;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Access.Components;
using Content.Shared.Atmos.Components;
using Content.Shared.Coordinates;
using Content.Shared.Database;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Maps;
using Content.Shared.NodeContainer;
using Content.Shared.Physics;
using Content.Shared.Shuttles.Components;
using Content.Shared.Whitelist;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem
{
    [Dependency] private ShipRepairSystem _repairs = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private FireControlSystem _fireControl = default!;
    [Dependency] private SharedHandsSystem _hands = default!;

    private void OnRepairMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardRepairMessage args)
    {
        if (!_enabled || args.UiKey is not ShipyardConsoleUiKey key || args.Actor is not { Valid: true } player)
            return;

        void Deny(string message)
        {
            ConsolePopup(player, Loc.GetString(message));
            PlayDenySound(player, uid, component);
        }

        if (TryComp<AccessReaderComponent>(uid, out var reader) && !_access.IsAllowed(player, uid, reader))
        {
            Deny("comms-console-permission-denied");
            return;
        }

        if (component.TargetIdSlot.Item is not { } card || !TryComp<ShuttleDeedComponent>(card, out var deed) ||
            deed.ShuttleUid is not { Valid: true } shuttle || TerminatingOrDeleted(shuttle) ||
            EntityManager.IsQueuedForDeletion(shuttle) || !HasComp<ShuttleComponent>(shuttle))
        {
            Deny("shipyard-console-no-deed");
            return;
        }

        if (_station.GetOwningStation(uid) == null || Transform(uid).GridUid is not { } stationGrid ||
            stationGrid == shuttle || HasComp<FTLComponent>(shuttle) || !_docking.AreGridsDocked(shuttle, stationGrid))
        {
            Deny("shipyard-console-sale-not-docked");
            return;
        }

        if (component.RepairTilePrice <= 0 || component.RepairChargePrice <= 0 ||
            !TryComp<MapGridComponent>(shuttle, out var grid) || !TryComp<ShipRepairDataComponent>(shuttle, out var data) ||
            TryComp<ShipRepairRestrictComponent>(shuttle, out var restrict) && _whitelist.IsWhitelistFail(restrict.ToolWhitelist, uid))
        {
            Deny("shipyard-repair-unavailable");
            return;
        }

        var plan = PlanRepairs((uid, component), (shuttle, grid), data);
        if (plan.Price <= 0 || plan.Price > int.MaxValue)
        {
            Deny("shipyard-repair-none");
            return;
        }

        var quote = new ShipyardRepairQuote(GetNetEntity(shuttle), plan.Tiles.Count, plan.Equipment.Count, (int) plan.Price);
        if (args.Quote != quote)
        {
            if (args.Quote != null)
                Deny("shipyard-repair-changed");
            _ui.ServerSendUiMessage(uid, key, new ShipyardRepairMessage { Quote = quote }, player);
            return;
        }

        if (!TryComp<BankAccountComponent>(player, out var bank) ||
            !TryApplyRepairs((uid, component), player, (shuttle, grid), data, plan, out var paid))
        {
            Deny("shipyard-repair-funds");
            return;
        }

        if (paid == 0)
        {
            ConsolePopup(player, Loc.GetString("shipyard-repair-failed", ("refund", quote.Price)));
            PlayDenySound(player, uid, component);
        }
        else
        {
            ConsolePopup(player, paid == quote.Price
                ? Loc.GetString("shipyard-repair-complete", ("price", paid))
                : Loc.GetString("shipyard-repair-partial", ("price", paid), ("refund", quote.Price - paid)));
            PlayConfirmSound(player, uid, component);
        }

        var value = CalculateShipResaleValue((uid, component), (int) _pricing.AppraiseGrid(shuttle, LacksPreserveOnSaleComp));
        RefreshState(uid, bank.Balance, _cash.GetCashBalance(uid), true, GetFullName(deed), value, card, key, deed.PurchasedWithVoucher);
    }

    private bool TryApplyRepairs(Entity<ShipyardConsoleComponent> console, EntityUid player, Entity<MapGridComponent> grid,
        ShipRepairDataComponent data, RepairPlan plan, out int paid)
    {
        paid = 0;
        var price = (int) plan.Price;
        if (_cash.TryGetCash(console, out var stack, out var available) && _stackSystem.GetCount(stack.Value.Owner) != available)
            return false;

        var cash = Math.Clamp(available, 0, price);
        var debit = price - cash;
        if (debit > 0 && !_bank.TryBankWithdraw(player, debit))
            return false;

        if (cash > 0 && !_cash.TryCashPayment(console, cash, out _))
        {
            RefundRepairs(player, debit, debit);
            return false;
        }

        var restored = 0;
        try
        {
            if (plan.Tiles.Count > 0)
            {
                _map.SetTiles(grid, grid.Comp, plan.Tiles);
                paid = plan.Tiles.Count * console.Comp.RepairTilePrice;
            }

            foreach (var (spec, cost) in plan.Equipment)
            {
                if (_repairs.ReinstateEntity((grid, data), spec) == null)
                    continue;

                paid += cost;
                restored++;
            }
        }
        finally
        {
            var refund = price - paid;
            if (refund > 0)
                RefundRepairs(player, debit, refund);

            _adminLogger.Add(LogType.ShipYardUsage, LogImpact.Low,
                $"{ToPrettyString(player):actor} requested repairs for {ToPrettyString(grid)} at {ToPrettyString(console)}. Restored {restored}/{plan.Equipment.Count} equipment, charged {paid} credits, refunded {refund}.");
        }

        if (restored > 0 && TryComp<FireControlGridComponent>(grid, out var fireControl))
            _fireControl.RefreshControllables(grid, fireControl);
        return true;
    }

    private void RefundRepairs(EntityUid player, int debit, int refund)
    {
        var bank = Math.Min(debit, refund);
        if (bank > 0 && _bank.TryBankDeposit(player, bank, tax: false))
            refund -= bank;

        if (refund > 0)
            _hands.PickupOrDrop(player, _stackSystem.Spawn(refund, CreditPrototype, player.ToCoordinates()));
    }

    private sealed class RepairPlan
    {
        public long Price;
        public List<(Vector2i, Tile)> Tiles = [];
        public List<(ShipRepairEntitySpecifier Spec, int Price)> Equipment = [];
    }

    private RepairPlan PlanRepairs(Entity<ShipyardConsoleComponent> console, Entity<MapGridComponent> grid, ShipRepairDataComponent data)
    {
        var plan = new RepairPlan();
        var prices = new Dictionary<int, int>();
        var guns = new List<(ShipRepairEntitySpecifier Spec, int Price)>();
        foreach (var (chunkIndex, chunk) in data.Chunks)
        {
            var origin = chunkIndex * data.ChunkSize;
            for (var i = 0; i < chunk.Tiles.Length; i++)
            {
                var expected = chunk.Tiles[i];
                if (expected == Tile.Empty.TypeId)
                    continue;

                var tile = origin + new Vector2i(i % data.ChunkSize, i / data.ChunkSize);
                var current = _map.GetTileRef(grid, tile).Tile;
                if (current.TypeId == expected || !IsMissingTile(expected, current))
                    continue;

                plan.Tiles.Add((tile, new Tile(expected)));
                plan.Price += console.Comp.RepairTilePrice;
            }

            foreach (var spec in chunk.Entities.Values)
            {
                if (spec.OriginalEntity is { } original && !TerminatingOrDeleted(GetEntity(original)))
                    continue;
                if ((uint) spec.ProtoIndex >= data.EntityPalette.Count ||
                    !_prototypeManager.TryIndex(data.EntityPalette[spec.ProtoIndex], out var proto) || proto.Abstract ||
                    !proto.TryComp<ShipRepairableComponent>(out var repair, Factory) ||
                    proto.TryComp<ShipRepairableRestrictComponent>(out var restriction, Factory) &&
                    _whitelist.IsWhitelistFail(restriction.ToolWhitelist, console))
                    continue;

                var tile = _map.LocalToTile(grid, grid.Comp, new EntityCoordinates(grid, spec.LocalPosition));
                var gun = proto.HasComp<HardpointAnchorableOnlyComponent>(Factory);
                if (RepairBlocked(grid, tile, proto, gun, chunk, spec))
                    continue;

                if (!prices.TryGetValue(spec.ProtoIndex, out var price))
                {
                    var estimate = _pricing.GetEstimatedPrice(proto);
                    var cost = estimate > 0 ? estimate : (double) Math.Max(1, repair.RepairCost) * console.Comp.RepairChargePrice;
                    if (!double.IsFinite(cost) || cost > int.MaxValue)
                        continue;
                    prices[spec.ProtoIndex] = price = (int) Math.Ceiling(cost);
                }

                plan.Price += price;
                (gun ? guns : plan.Equipment).Add((spec, price));
            }
        }

        plan.Equipment.AddRange(guns);
        return plan;
    }

    private bool IsMissingTile(int expected, Tile current)
    {
        if (!_tiles.TryGetDefinition(expected, out var definition))
            return false;
        if (current.IsEmpty)
            return true;

        for (var i = 0; i < _tiles.Count && definition is ContentTileDefinition tile; i++)
        {
            if (string.IsNullOrEmpty(tile.BaseTurf) || !_tiles.TryGetDefinition(tile.BaseTurf, out definition))
                break;
            if (definition.TileId == current.TypeId)
                return true;
        }
        return false;
    }

    private bool RepairBlocked(Entity<MapGridComponent> grid, Vector2i tile, EntityPrototype proto, bool gun,
        ShipRepairChunk chunk, ShipRepairEntitySpecifier spec)
    {
        NodeContainerComponent? nodes = null;
        var layer = spec.PipeLayer;
        if (layer != null)
        {
            if (!proto.TryComp<AtmosPipeLayersComponent>(out var pipe, Factory) || pipe.PipeLayersLocked && pipe.CurrentPipeLayer != layer)
                return true;
            if (pipe.PipeLayersLocked)
                layer = null;
            if (proto.HasComp<PipeRestrictOverlapComponent>(Factory))
                proto.TryComp(out nodes, Factory);
        }

        proto.TryComp<HardpointComponent>(out var mount, Factory);
        foreach (var other in _map.GetAnchoredEntities(grid, tile))
        {
            if (MetaData(other).EntityPrototype?.ID == proto.ID || gun && HasComp<HardpointAnchorableOnlyComponent>(other) ||
                mount != null && HasComp<HardpointComponent>(other))
                return true;

            if (mount != null && TryComp<HardpointAnchorableOnlyComponent>(other, out var weapon))
            {
                if (!SharedHardpointSystem.CanLinkGun(mount, weapon))
                    return true;
                continue;
            }

            if (nodes != null && TryComp<NodeContainerComponent>(other, out var existing) &&
                PipeRestrictOverlapSystem.PipeNodesOverlap(nodes, spec.Rotation, layer, (other, existing, Transform(other))))
                return true;

            if (!TryComp<PhysicsComponent>(other, out var body) || (body.CollisionLayer & (int) CollisionGroup.MobMask) == 0)
                continue;

            var net = GetNetEntity(other);
            if (!chunk.Entities.Values.Any(s => s.OriginalEntity == net))
                return true;
        }
        return false;
    }
}
