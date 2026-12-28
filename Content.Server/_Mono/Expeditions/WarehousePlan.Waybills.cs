using System.Numerics;
using System.Runtime.InteropServices;
using Content.Shared._Mono.Expeditions;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    internal record struct DeliveryStop(Vector2i Tile, DistrictPlace Place, string Sector);
    internal sealed record Delivery(DistrictPlace Origin, DeliveryStop Pickup, DeliveryStop Drop, List<int> Stock);

    internal List<Delivery> Waybills(FreightDistrictDunGen district, Random dispatch, List<Vector2i> copies)
    {
        var deliveries = new List<Delivery>(2);
        if (Shared?.Dispatch is not { Items: > 0 } settings || Chart == null || FreightDesk == null)
            return deliveries;

        var occupied = new HashSet<Vector2i>(Contents.Count);
        if (Stores != null)
        {
            occupied.UnionWith(Stores.Stock.Keys);
            occupied.UnionWith(Stores.ParcelCrates);
        }

        var research = new List<int>();
        var surplus = new List<int>();
        var lab = Chart.Lots.Find(lot => lot.Place == DistrictPlace.Laboratory).Bounds;
        var store = Chart.Lots.Find(lot => lot.Place == DistrictPlace.Surplus).Bounds;
        for (var i = 0; i < Contents.Count; i++)
        {
            var (tile, item, _) = Contents[i];
            occupied.Add(tile);
            if (tile == FreightDesk || tile == LabDesk || tile == SurplusDesk || tile == ChargeFloor ||
                tile == JammerFloor || item == district.WeaponCase || item == district.ResearchDisk || item == district.LabEquipment)
                continue;

            if (lab.Contains(tile) && district.LabSalvage.Contains(item))
                research.Add(i);
            else if (store.Contains(tile) && district.SurplusStock.Contains(item) && Fixtures.GetValueOrDefault(tile) != style.Pallet)
                surplus.Add(i);
            else if (Fixtures.GetValueOrDefault(tile) == style.FoldingTable && style.Stationery.Contains(item))
                copies.Add(tile);
        }

        var addresses = new HashSet<(DistrictPlace, string)>();
        var ambiguous = new HashSet<(DistrictPlace, string)>();
        foreach (var lot in Chart.Lots)
        {
            if (Chart.Sector(lot.Bounds.Center) is { } sector && !addresses.Add((lot.Place, sector)))
                ambiguous.Add((lot.Place, sector));
        }

        var pickups = new List<DeliveryStop>();
        var drops = new List<DeliveryStop>();
        foreach (var (bounds, place) in Chart.Lots)
        {
            if (place is DistrictPlace.Warehouse or DistrictPlace.Surplus or DistrictPlace.Laboratory or
                DistrictPlace.Building or DistrictPlace.Park or DistrictPlace.Camp ||
                Chart.Sector(bounds.Center) is not { } sector)
                continue;

            var post = place == DistrictPlace.PostOffice;
            if (!post && ambiguous.Contains((place, sector)))
                continue;

            Vector2i? table = null;
            Vector2i? crate = null;
            for (var x = bounds.Left + 1; x < bounds.Right - 1; x++)
            for (var y = bounds.Bottom + 1; y < bounds.Top - 1; y++)
            {
                var tile = new Vector2i(x, y);
                if (!Fixtures.TryGetValue(tile, out var fixture) || !BesideAisle(tile))
                    continue;

                if (post && fixture == district.Counter)
                {
                    copies.Add(tile);
                    post = false;
                }
                if (occupied.Contains(tile) || Chart.Sector(tile) != sector)
                    continue;

                if (style.Crates.Contains(fixture))
                    crate ??= tile;
                else if (fixture == district.Counter || fixture == district.ParlorTable || style.Desks.Contains(fixture))
                    table ??= tile;
            }

            if (ambiguous.Contains((place, sector)))
                continue;
            if (table is { } desk && place != DistrictPlace.PostOffice)
                pickups.Add(new DeliveryStop(desk, place, sector));
            if (crate is { } spot)
                drops.Add(new DeliveryStop(spot, place, sector));
        }

        if (copies.Count == 0)
            return deliveries;

        dispatch.Shuffle(CollectionsMarshal.AsSpan(pickups));
        dispatch.Shuffle(CollectionsMarshal.AsSpan(drops));
        var priority = Chart.Layout switch
        {
            DistrictLayout.Industrial => DistrictPlace.Works,
            DistrictLayout.Cordon => DistrictPlace.Hospital,
            DistrictLayout.Evacuation => DistrictPlace.Housing,
            _ => DistrictPlace.PostOffice,
        };
        var pickupFirst = Chart.Layout is DistrictLayout.Evacuation or DistrictLayout.Cordon;
        var starts = pickupFirst ? pickups : drops;
        var ends = pickupFirst ? drops : pickups;
        Prefer(starts, priority);
        if (dispatch.Next(2) == 0)
        {
            RouteGoods(DistrictPlace.Laboratory, research);
            RouteGoods(DistrictPlace.Surplus, surplus);
        }
        else
        {
            RouteGoods(DistrictPlace.Surplus, surplus);
            RouteGoods(DistrictPlace.Laboratory, research);
        }
        return deliveries;

        bool BesideAisle(Vector2i tile) => Dungeon.CorridorTiles.Contains(tile + Vector2i.Right) ||
            Dungeon.CorridorTiles.Contains(tile + Vector2i.Left) || Dungeon.CorridorTiles.Contains(tile + Vector2i.Up) ||
            Dungeon.CorridorTiles.Contains(tile + Vector2i.Down);

        static void Prefer(List<DeliveryStop> stops, DistrictPlace place)
        {
            var index = stops.FindIndex(stop => stop.Place == place);
            if (index > 0)
                (stops[0], stops[index]) = (stops[index], stops[0]);
        }

        bool Used(string sector) => deliveries.Count > 0 &&
            (deliveries[0].Pickup.Sector == sector || deliveries[0].Drop.Sector == sector);

        void RouteGoods(DistrictPlace source, List<int> stock)
        {
            if (stock.Count / 2 < settings.Items)
                return;

            foreach (var first in starts)
            {
                if (Used(first.Sector))
                    continue;
                foreach (var last in ends)
                {
                    if (first.Sector == last.Sector || Used(last.Sector) ||
                        Vector2.Distance(first.Tile, last.Tile) < settings.MinDistance)
                        continue;

                    dispatch.Shuffle(CollectionsMarshal.AsSpan(stock));
                    stock.RemoveRange(stock.Count / 2, stock.Count - stock.Count / 2);
                    deliveries.Add(pickupFirst
                        ? new Delivery(source, first, last, stock)
                        : new Delivery(source, last, first, stock));
                    return;
                }
            }
        }
    }
}
