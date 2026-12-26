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
            seals.Pair(crate, tag, serial, Address(run.Drop));
            entries.Add(Loc.GetString(lab ? "district-waybill-lab" : "district-waybill-surplus",
                ("serial", serial), ("pickup", Address(run.Pickup))));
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
        foreach (var copy in copies)
        {
            var sheet = _entManager.SpawnAtPosition(settings.Sheet, Center(copy).Offset(new Vector2(-0.28f, -0.17f)));
            paper.SetContent((sheet, _entManager.GetComponent<PaperComponent>(sheet)), body);
            await SuspendDungeon();
            if (!ValidateResume())
                return;
        }
    }

    private static string Address(WarehousePlan.DeliveryStop stop)
    {
        var place = Loc.GetString($"district-map-{stop.Place.ToString().ToLowerInvariant()}");
        return Loc.GetString("district-map-place-sector", ("place", place), ("sector", stop.Sector));
    }
}
