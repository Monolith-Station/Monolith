using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._Mono.Expeditions;
using Content.Server.Research.Disk;
using Content.Server.Salvage;
using Content.Server.Storage.Components;
using Content.Server.Storage.EntitySystems;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Item;
using Content.Shared.Paper;
using Content.Shared.Stacks;
using Robust.Shared.Map;
using Robust.Shared.Utility;

namespace Content.Server.Procedural.DungeonJob;

public sealed partial class DungeonJob
{
    private async Task DispatchFreight(WarehousePlan plan, FreightDistrictDunGen district, DistrictDispatch settings)
    {
        var dispatch = new Random(_seed);
        var copies = new List<Vector2i>();
        var deliveries = plan.Waybills(district, dispatch, copies);
        if (deliveries.Count == 0)
            return;

        await SuspendDungeon();
        if (!ValidateResume())
            return;

        var storage = _entManager.System<EntityStorageSystem>();
        var seals = _entManager.System<DistrictSealSystem>();
        var entries = new List<string>();
        var chart = plan.Chart is { Layout: DistrictLayout.Freight } freight ? freight : null;
        var carbons = chart == null ? null : new List<(EntityUid Tag, string Load, string Drop)>(deliveries.Count);
        var unpacked = new List<int>();
        var spawned = new List<EntityUid>();
        var shipment = new List<(EntityUid Item, EntityCoordinates Source)>();
        void Collect(Entity<MetaDataComponent> ent) => spawned.Add(ent.Owner);
        EntityCoordinates Center(Vector2i tile) => _maps.GridTileToLocal(_gridUid, _grid, tile);

        foreach (var run in deliveries)
        {
            shipment.Clear();
            foreach (var index in run.Stock)
            {
                var (tile, item, rotation) = plan.Contents[index];
                spawned.Clear();
                _entManager.EntityInitialized += Collect;
                try
                {
                    var marker = _entManager.SpawnAtPosition(item, Center(tile));
                    if (rotation != Angle.Zero)
                        _transform.SetLocalRotation(marker, rotation);
                }
                finally
                {
                    _entManager.EntityInitialized -= Collect;
                }

                unpacked.Add(index);
                foreach (var cargo in spawned)
                {
                    if (!_xformQuery.TryComp(cargo, out var xform) || xform.Anchored || xform.ParentUid != _gridUid ||
                        _entManager.IsQueuedForDeletion(cargo) || !_entManager.HasComponent<ItemComponent>(cargo) ||
                        _entManager.HasComponent<StackComponent>(cargo) || _entManager.HasComponent<ResearchDiskComponent>(cargo) ||
                        _entManager.HasComponent<DistrictManifestComponent>(cargo) || _entManager.HasComponent<DistrictTargetComponent>(cargo) ||
                        _maps.LocalToTile(_gridUid, _grid, xform.Coordinates) != tile)
                        continue;

                    shipment.Add((cargo, xform.Coordinates));
                    if (shipment.Count == settings.Items)
                        break;
                }

                await SuspendDungeon();
                if (!ValidateResume())
                    return;
                if (shipment.Count == settings.Items)
                    break;
            }

            if (shipment.Count != settings.Items)
                continue;

            var crate = _entManager.SpawnAtPosition(settings.Crate, Center(run.Drop.Tile));
            var bin = _entManager.GetComponent<EntityStorageComponent>(crate);
            foreach (var (cargo, source) in shipment)
            {
                if (bin.Open || !_xformQuery.TryComp(cargo, out var xform) || xform.Coordinates != source ||
                    _entManager.IsQueuedForDeletion(cargo) || !storage.CanInsert(cargo, crate, bin) ||
                    !storage.Insert(cargo, crate, bin))
                    break;
            }
            if (bin.Contents.ContainedEntities.Count != settings.Items)
            {
                foreach (var (cargo, source) in shipment)
                {
                    if (bin.Contents.Contains(cargo) && storage.Remove(cargo, crate, bin))
                        _transform.SetCoordinates(cargo, source);
                }
                _entManager.QueueDeleteEntity(crate);
                continue;
            }

            plan.Fixtures.Remove(run.Drop.Tile);
            var tag = _entManager.SpawnAtPosition(settings.Tag, Center(run.Pickup.Tile));
            var lab = run.Origin == DistrictPlace.Laboratory;
            var number = dispatch.Next(1000, 10000);
            var serial = lab ? $"L-{number}" : $"S-{number}";
            var destination = Address(run.Drop);
            seals.Pair(crate, tag, serial, destination);
            entries.Add(Loc.GetString(lab ? "district-waybill-lab" : "district-waybill-surplus",
                ("serial", serial), ("pickup", Address(run.Pickup))));
            if (carbons != null)
            {
                var load = string.Join(", ", shipment.Select(item =>
                    FormattedMessage.EscapeText(_entManager.GetComponent<MetaDataComponent>(item.Item).EntityName)));
                carbons.Add((tag,
                    Loc.GetString("district-carbon-entry", ("serial", serial), ("detail", load)),
                    Loc.GetString("district-carbon-entry", ("serial", serial), ("detail", destination))));
            }
        }

        unpacked.Sort();
        for (var i = unpacked.Count - 1; i >= 0; i--)
            plan.Contents.RemoveAt(unpacked[i]);
        if (entries.Count == 0)
            return;

        var heading = plan.Raid?.Layout switch
        {
            DistrictLayout.Industrial => "district-waybill-works",
            DistrictLayout.Cordon => "district-waybill-cordon",
            DistrictLayout.Evacuation => "district-waybill-evacuation",
            _ => "district-waybill-freight",
        };
        var body = Loc.GetString("district-waybill-sheet", ("heading", Loc.GetString(heading)),
            ("entries", string.Join("\n\n", entries)));
        var paper = _entManager.System<PaperSystem>();
        var sheets = chart == null ? null : new List<(EntityUid Sheet, Vector2i Tile)>(copies.Count);
        foreach (var copy in copies)
        {
            var sheet = _entManager.SpawnAtPosition(settings.Sheet, Center(copy).Offset(new Vector2(-0.28f, -0.17f)));
            if (sheets == null)
                paper.SetContent((sheet, _entManager.GetComponent<PaperComponent>(sheet)), body);
            else
                sheets.Add((sheet, copy));

            await SuspendDungeon();
            if (!ValidateResume())
                return;
        }

        if (chart != null && sheets != null && carbons != null)
            FileWaybills(plan, district, chart, paper, body, sheets, carbons);
    }

    private void FileWaybills(WarehousePlan plan, FreightDistrictDunGen district, DistrictChart chart, PaperSystem paper,
        string body, List<(EntityUid Sheet, Vector2i Tile)> sheets, List<(EntityUid Tag, string Load, string Drop)> carbons)
    {
        var offices = new List<string>();
        var desks = new List<string>();
        var records = new List<(Entity<PaperComponent> Sheet, DistrictCarbonComponent Carbon, bool Postal)>(sheets.Count);
        foreach (var (sheet, tile) in sheets)
        {
            if (!_entManager.TryGetComponent<PaperComponent>(sheet, out var page) || _entManager.IsQueuedForDeletion(sheet))
                continue;

            var postal = plan.Fixtures.GetValueOrDefault(tile) == district.Counter;
            var place = postal ? DistrictPlace.PostOffice : DistrictPlace.Warehouse;
            if (!page.EditingDisabled || !_entManager.TryGetComponent<DistrictCarbonComponent>(sheet, out var carbon) ||
                CopySector(chart, tile, place) is not { } sector)
            {
                paper.SetContent((sheet, page), body);
                continue;
            }

            records.Add(((sheet, page), carbon, postal));
            var sectors = postal ? offices : desks;
            if (!sectors.Contains(sector))
                sectors.Add(sector);
        }

        (string Pending, string Traced)? packing = null, post = null;
        foreach (var (sheet, carbon, postal) in records)
        {
            var text = postal ? (post ??= CarbonText(true, desks)) : (packing ??= CarbonText(false, offices));
            carbon.TracedText = text.Traced;
            paper.SetContent(sheet, text.Pending);
        }

        if (post == null)
            return;

        foreach (var (tag, _, _) in carbons)
        {
            if (_entManager.HasComponent<DistrictClaimTagComponent>(tag) && !_entManager.IsQueuedForDeletion(tag))
                _entManager.EnsureComponent<DistrictFiledClaimComponent>(tag);
        }

        (string Pending, string Traced) CarbonText(bool postal, List<string> opposite)
        {
            var index = opposite.Count == 0 ? string.Empty : "\n" + Loc.GetString(
                postal ? "district-carbon-desks" : "district-carbon-offices", ("sectors", string.Join(", ", opposite)));
            var lines = string.Join("\n", carbons.Select(entry => postal ? entry.Drop : entry.Load));
            return (body + "\n\n" + Loc.GetString(postal ? "district-carbon-post-hint" : "district-carbon-packing-hint") + index,
                body + "\n\n" + Loc.GetString(postal ? "district-carbon-post" : "district-carbon-packing", ("entries", lines)) + index);
        }
    }

    private static string? CopySector(DistrictChart chart, Vector2i tile, DistrictPlace place)
    {
        foreach (var lot in chart.Lots)
        {
            if (lot.Place == place && lot.Bounds.ContainsTile(tile, place == DistrictPlace.Warehouse))
                return chart.Sector(lot.Bounds.Center);
        }
        return null;
    }

    private static string Address(WarehousePlan.DeliveryStop stop)
    {
        var place = Loc.GetString($"district-map-{stop.Place.ToString().ToLowerInvariant()}");
        return Loc.GetString("district-map-place-sector", ("place", place), ("sector", stop.Sector));
    }
}
