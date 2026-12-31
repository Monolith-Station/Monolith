using System.Linq;
using System.Threading.Tasks;
using Content.Server._Mono.Expeditions;
using Content.Server.Light.EntitySystems;
using Content.Server.Parallax;
using Content.Server.Salvage;
using Content.Server.Storage.Components;
using Content.Server.Storage.EntitySystems;
using Content.Shared.EntityTable;
using Content.Shared.Item;
using Content.Shared.Light.Components;
using Content.Shared.Lock;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Paper;
using Content.Shared.Procedural;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server.Procedural.DungeonJob;

public sealed partial class DungeonJob
{
    private Dictionary<DistrictOrders, DistrictContract> _contracts = new();
    private DistrictChart? _districtChart;

    private async Task<Dungeon> GenerateSharedDistrict(Vector2i position, SharedDistrictDunGen settings,
        HashSet<Vector2i> reserved, Random random)
    {
        var salvage = _entManager.System<SalvageSystem>();
        if (_prototype.Index(settings.Raid).Layers is not [DistrictRaidDunGen fallback])
        {
            LogDataError(typeof(SharedDistrictDunGen));
            return Dungeon.Empty;
        }
        var raid = salvage.PreparedRaid(_gridUid) ?? fallback;
        if (!salvage.CanOpenDistrict(_gridUid) || settings.Lanes is < 2 or > 64 || settings.Clearance <= 0 ||
            settings.DistressCooldown <= TimeSpan.Zero || settings.ReturnDistance <= 0 || settings.Startup <= TimeSpan.Zero || settings.ExitMargin <= TimeSpan.Zero ||
            settings.Travel <= TimeSpan.FromSeconds(_entManager.System<Content.Server.Shuttles.Systems.ShuttleSystem>().DefaultArrivalTime) ||
            settings.ReinforcementSeconds.X <= 0 || settings.ReinforcementSeconds.Y < settings.ReinforcementSeconds.X ||
            settings.ReinforcementSeconds.Y >= settings.Duration.TotalSeconds || settings.ReinforcementRetry <= TimeSpan.Zero ||
            settings.ReinforcementClearance <= 0 || settings.ScavengerLimit <= 0 ||
            !ValidRewards(settings) || settings.FreightDelay < TimeSpan.Zero ||
            settings.Dispatch is { } dispatch && (dispatch.Items <= 0 || !float.IsFinite(dispatch.MinDistance) || dispatch.MinDistance < 0) ||
            settings.Levels is { } levels && (levels.Towers < 1 || levels.ServiceStops < 2 ||
                levels.ServiceWings is < 0 or > 8 || levels.ServiceRooms is < 0 or > 72 ||
                levels.Mattresses.Count == 0 || levels.Wrecks.Count == 0 || levels.Litter.Count == 0 ||
                levels.Wrappers.Count == 0 ||
                levels.LightSpacing < 1 || levels.CaveLinks is < 0 or > 6 || levels.ChamberChance is not (>= 0 and <= 1)) ||
            settings.ThirdContractPopulation < 1 || settings.MusicLead <= TimeSpan.Zero || settings.MusicLead >= settings.Duration ||
            settings.ShopInterval < 1 || settings.IndoorWanderers < 0 || settings.IndoorChance is not (>= 0 and <= 1) ||
            settings.RelayTime <= TimeSpan.Zero || settings.RelayRange <= 0 || settings.SafeTime <= TimeSpan.Zero ||
            settings.OverrideDelay <= TimeSpan.Zero || settings.OverrideWindow <= TimeSpan.Zero ||
            settings.Duration <= settings.Startup + settings.Travel + settings.ExitMargin + settings.FreightDelay ||
            _prototype.Index(raid.District).Layers is not [FreightDistrictDunGen district])
        {
            LogDataError(typeof(SharedDistrictDunGen));
            return Dungeon.Empty;
        }

        var result = await GenerateDistrict(position, district, reserved, random, raid, settings);
        if (result != Dungeon.Empty && _districtChart != null && salvage.CanOpenDistrict(_gridUid))
            salvage.OpenDistrict(_gridUid, settings, _districtChart, _contracts);
        return result;
    }

    private static string ShiftDirections(DistrictChart chart, FreightDistrictDunGen district)
    {
        var works = chart.Layout == DistrictLayout.Industrial;
        var destination = works ? DistrictPlace.Works : DistrictPlace.Hospital;
        var entries = new List<string>();
        var number = 0;
        foreach (var lot in chart.Lots)
        {
            if (lot.Place != destination)
                continue;

            number++;
            if (!works && number > district.ResuscitationLots)
                break;
            if (chart.Sector(lot.Bounds.Center) is not { } sector)
                continue;

            entries.Add(works
                ? Loc.GetString("district-press-bay", ("number", number), ("sector", sector))
                : sector);
        }

        if (entries.Count == 0)
            return string.Empty;

        return works
            ? Loc.GetString("district-press-directory", ("bays", string.Join("   ", entries)))
            : Loc.GetString("cordon-compression-theatres", ("sectors", string.Join(", ", entries)));
    }

    private bool ValidRewards(SharedDistrictDunGen settings)
    {
        var risks = settings.Risks;
        if (risks.Counts.Count == 0 || risks.Counts.Exists(count => count is < 0 or > 3) ||
            risks.SignalInterval <= TimeSpan.Zero || risks.ReserveInterval <= TimeSpan.Zero ||
            !(risks.GasRange > 0) || !(risks.ReserveDistance > 0))
            return false;
        var percent = 100L;
        foreach (var (risk, bonus) in risks.Bonuses)
        {
            if (!Enum.IsDefined(risk) || bonus is <= 0 or > 100)
                return false;
            percent += bonus;
        }
        var limit = _entManager.System<SharedStackSystem>().GetMaxCount("SpaceCash") * 100L / percent;
        for (var flag = 1; flag <= byte.MaxValue; flag <<= 1)
        {
            var reward = settings.ContractRewards.GetValueOrDefault((DistrictOrders) flag);
            if (reward <= 0 || reward > limit)
                return false;
        }
        return true;
    }

    private async Task<Dungeon> GenerateRaid(Vector2i position, DistrictRaidDunGen raid, HashSet<Vector2i> reserved, Random random)
    {
        if (_prototype.Index(raid.District).Layers is not [FreightDistrictDunGen district])
        {
            LogDataError(typeof(DistrictRaidDunGen));
            return Dungeon.Empty;
        }

        return await GenerateDistrict(position, district, reserved, random, raid);
    }

    private async Task<Dungeon> GenerateDistrict(Vector2i position, FreightDistrictDunGen district, HashSet<Vector2i> reserved,
        Random random, DistrictRaidDunGen? raid = null, SharedDistrictDunGen? shared = null)
    {
        if (raid is { Layout: not DistrictLayout.Freight } && (raid.SpecialtyLots is < 1 or > 12 || raid.Supplies == null) ||
            district.Radius is < 200 or > 300 || district.PatrolStep is < 4 or > 8 ||
            district.GridExtent is < 57 or > 120 || district.ParkBlocks is < 0 or > 4 ||
            district.Dressings.Count == 0 || district.Dishes.Count == 0 || district.Salvage.Count == 0 ||
            district.LoadingText.Count != 3 || raid is { Layout: DistrictLayout.Industrial } && district.BayNumbers.Count < raid.SpecialtyLots ||
            district.Stops.Count == 0 || district.Stops.Exists(stop => stop.Stock.Count == 0) ||
            district.Veins.Count == 0 || district.Wreckage.Count == 0 ||
            district.LabSalvage.Count == 0 || district.SurplusStock.Count == 0 ||
            district.Shrubs.Count == 0 || district.Flowers.Count == 0 || district.ArcadeCabinets.Count == 0 ||
            _prototype.Index(district.Warehouse).Layers is not [WarehouseDunGen style])
        {
            LogDataError(typeof(FreightDistrictDunGen));
            return Dungeon.Empty;
        }

        return await GenerateWarehouse(position, style, reserved, random, district, raid: raid, shared: shared);
    }

    private async Task<Dungeon> GenerateCqc(Vector2i position, CqcDunGen cqc, HashSet<Vector2i> reserved, Random random)
    {
        if (cqc.Bay is < 9 or > 14 || _prototype.Index(cqc.Warehouse).Layers is not [WarehouseDunGen style])
        {
            LogDataError(typeof(CqcDunGen));
            return Dungeon.Empty;
        }

        return await GenerateWarehouse(position, style, reserved, random, cqc: cqc);
    }

    private void StockDistrictFixture(ProtoId<EntityTablePrototype> table, Random random, EntityUid entity, EntityCoordinates coords)
    {
        foreach (var item in _entManager.System<EntityTableSystem>().GetSpawns(_prototype.Index(table).Table, random))
        {
            if (_entManager.TryGetComponent<EntityStorageComponent>(entity, out var bin) &&
                _entManager.TrySpawnInContainer(item, entity, bin.Contents.ID, out _))
                continue;

            var loot = _entManager.SpawnAtPosition(item, coords);
            if (_entManager.TryGetComponent<StorageComponent>(entity, out var drawer))
                _entManager.System<StorageSystem>().Insert(entity, loot, out _, storageComp: drawer,
                    playSound: false, stackAutomatically: false);
        }
    }

    private void StockDistrictContainer(EntityUid container, EntityUid item)
    {
        if (_entManager.IsQueuedForDeletion(container) || _entManager.IsQueuedForDeletion(item) ||
            !_xformQuery.TryComp(container, out var target) || target.ParentUid != _gridUid ||
            !_xformQuery.TryComp(item, out var source) || source.ParentUid != _gridUid || source.Anchored ||
            !_entManager.HasComponent<ItemComponent>(item) || _entManager.System<LockSystem>().IsLocked(container))
            return;

        if (_entManager.TryGetComponent<EntityStorageComponent>(container, out var bin))
        {
            var storage = _entManager.System<EntityStorageSystem>();
            if (!bin.Open && bin.Contents.ContainedEntities.Count == 0 && storage.CanInsert(item, container, bin))
                storage.Insert(item, container, bin);
        }
        else if (_entManager.TryGetComponent<StorageComponent>(container, out var drawer) &&
                 drawer.Container.ContainedEntities.Count == 0)
        {
            _entManager.System<StorageSystem>().Insert(container, item, out _, storageComp: drawer,
                playSound: false, stackAutomatically: false);
        }
    }

    private async Task<Dungeon> GenerateWarehouse(Vector2i position, WarehouseDunGen style, HashSet<Vector2i> reserved,
        Random random, FreightDistrictDunGen? district = null, CqcDunGen? cqc = null, DistrictRaidDunGen? raid = null,
        SharedDistrictDunGen? shared = null)
    {
        if (style.Storage.Count == 0 || style.Office.Count == 0 || style.Workshop.Count == 0 ||
            style.Crates.Count == 0 || style.Containers.Count == 0 || style.Freight.Count == 0 ||
            style.Refuse.Count == 0 || style.Tires.Count == 0 || style.YardClutter.Count == 0 || style.Stones.Count == 0 ||
            style.Pebbles.Count == 0 || style.Grime.Count == 0 ||
            style.Parts.Count == 0 || style.Racks.Count == 0 || style.Packing.Count == 0 ||
            style.Benches.Count == 0 || style.Cabinets.Count == 0 || style.Desks.Count == 0 ||
            style.Chairs.Count == 0 || style.Plants.Count == 0 || style.Amenities.Count == 0 ||
            style.Drinks.Count == 0 || style.Filing.Count == 0 || style.Stationery.Count == 0 || style.OfficeClutter.Count == 0)
        {
            LogDataError(typeof(WarehouseDunGen));
            return Dungeon.Empty;
        }

        var plan = new WarehousePlan(position, style, random, _seed) { Raid = raid, Shared = shared };
        if (shared != null && district != null)
            plan.RadiusOverride = _entManager.System<SalvageSystem>().DistrictRadius(_gridUid, district.Radius);

        if (cqc != null)
            plan.BuildCqc(cqc);
        else
            await plan.Generate(district, SuspendDungeon);
        if (!ValidateResume() || reserved.Overlaps(plan.Floors.Keys))
            return Dungeon.Empty;

        await _entManager.System<BiomeSystem>().ReserveDistrict(_gridUid, _grid, plan.Floors.Keys, SuspendDungeon);
        if (!ValidateResume())
            return Dungeon.Empty;

        var biome = _entManager.System<SalvageSystem>().PreparedBiome(_gridUid);
        var batch = new List<(Vector2i, Tile)>(128);
        foreach (var (tile, floor) in plan.Floors)
        {
            var surface = biome?.Lawn is { } lawn && floor == district?.Lawn ? lawn : floor;
            batch.Add((tile, _tile.GetVariantTile(_prototype.Index(surface), random)));
            if (batch.Count < 128)
                continue;

            _maps.SetTiles(_gridUid, _grid, batch);
            batch.Clear();
            await SuspendDungeon();
            if (!ValidateResume())
                return Dungeon.Empty;
        }

        if (batch.Count > 0)
            _maps.SetTiles(_gridUid, _grid, batch);

        var roofs = _entManager.System<RoofSystem>();
        var roof = _entManager.EnsureComponent<RoofComponent>(_gridUid);
        foreach (var bounds in plan.Roofs)
        {
            for (var x = bounds.Left; x < bounds.Right; x++)
            for (var y = bounds.Bottom; y < bounds.Top; y++)
                roofs.SetRoof((_gridUid, _grid, roof), new Vector2i(x, y), true);

            await SuspendDungeon();
            if (!ValidateResume())
                return Dungeon.Empty;
        }

        foreach (var (tile, decal, rotation) in plan.Markings)
        {
            var coords = _maps.GridTileToLocal(_gridUid, _grid, tile).Offset(-_grid.TileSizeHalfVector);
            Color? tint = district != null && district.MarkingColors.TryGetValue(decal, out var color) ? color : null;
            var trim = decal == style.Trim || district != null && (decal == district.LaneLine ||
                decal == district.GalleryLine || decal == district.RoadEdge || decal == district.RoadBend ||
                decal == district.RoadCorner);
            var layer = trim ? -1 : decal == style.Stripe ? 1 : 0;
            var marking = biome?.GroundCover is { Count: > 0 } cover && district != null &&
                (district.Shrubs.Contains(decal) || district.Flowers.Contains(decal))
                ? cover[random.Next(cover.Count)] : decal;
            _decals.TryAddDecal(marking, coords, out _, tint, rotation, layer, cleanable: style.Grime.Contains(decal));
            await SuspendDungeon();
            if (!ValidateResume())
                return Dungeon.Empty;
        }

        WarehousePlan.Storeys? storeys = null;
        if (shared?.Levels is { } levels && district != null && plan.Chart is { } chart)
        {
            storeys = await plan.PlanLevels(district, levels, chart, new Random(_seed), SuspendDungeon);
            if (!ValidateResume())
                return Dungeon.Empty;
        }

        if (shared?.Dispatch is { } dispatch && district != null)
        {
            await DispatchFreight(plan, district, dispatch);
            if (!ValidateResume())
                return Dungeon.Empty;
        }

        if (shared != null && district != null && plan.Chart != null)
        {
            _contracts = _entManager.System<SalvageSystem>().SelectOrders(plan, shared);
            foreach (var contract in _contracts.Values)
                plan.ApplyDefenses(contract, district, shared.Risks);
        }

        var lootRandom = new Random(_seed);
        var cargo = shared == null ? null : _prototype.Index(shared.Cargo).Table;
        var crates = shared == null ? null : new HashSet<EntProtoId>(style.Crates);
        var stock = plan.Stores?.Stock;
        var containers = stock == null ? null : new Dictionary<Vector2i, EntityUid>(stock.Count);
        var cords = plan.BellCords;
        var caches = cords == null ? null : new Dictionary<Vector2i, EntityUid>(cords.Count);
        foreach (var (tile, fixture) in plan.Fixtures)
        {
            var (prototype, rotation) = district != null && fixture == district.Counter
                ? plan.CounterAt(tile, district)
                : (fixture, Angle.Zero);
            if (biome?.Tree is { } tree && fixture == district?.Tree)
                prototype = tree;
            var coords = _maps.GridTileToLocal(_gridUid, _grid, tile);
            if (crates?.Contains(fixture) == true && stock?.ContainsKey(tile) != true)
                prototype = _entManager.System<EntityTableSystem>().GetSpawns(cargo, lootRandom).FirstOrDefault(prototype);

            var entity = _entManager.SpawnAtPosition(prototype, coords);
            if (stock != null && stock.TryGetValue(tile, out var source))
                containers!.Add(source, entity);
            else if (prototype == fixture && shared != null && shared.Stock.TryGetValue(fixture, out var table))
                StockDistrictFixture(table, lootRandom, entity, coords);
            if (cords != null && cords.TryGetValue(tile, out var bell))
                caches!.Add(bell, entity);
            if (cqc != null && prototype == style.Wall)
                _entManager.EnsureComponent<ExpeditionPracticeWallComponent>(entity);
            if (rotation != Angle.Zero)
                _transform.SetLocalRotation(entity, rotation);
            await SuspendDungeon();
            if (!ValidateResume())
                return Dungeon.Empty;
        }

        var note = raid?.Layout switch
        {
            DistrictLayout.Industrial => shared?.FoundryNote,
            DistrictLayout.Cordon => shared?.CordonNote,
            _ => null,
        };
        string? directions = null;
        foreach (var (tile, item, rotation) in plan.Contents)
        {
            var entity = _entManager.SpawnAtPosition(item, _maps.GridTileToLocal(_gridUid, _grid, tile));
            if (containers != null && containers.Remove(tile, out var container))
                StockDistrictContainer(container, entity);
            if (caches != null && item == shared?.MusterBell && caches.Remove(tile, out var cache) &&
                _entManager.HasComponent<DistrictMusterComponent>(entity) && _entManager.HasComponent<EntityStorageComponent>(cache))
                _entManager.EnsureComponent<DistrictBellCordComponent>(cache).Bell = entity;
            if (item == note && plan.Chart != null && district != null &&
                _entManager.TryGetComponent<PaperComponent>(entity, out var paper))
            {
                directions ??= ShiftDirections(plan.Chart, district);
                if (directions.Length != 0)
                    _entManager.System<PaperSystem>().SetContent((entity, paper), $"{paper.Content}\n\n{directions}");
            }

            if (rotation != Angle.Zero)
                _transform.SetLocalRotation(entity, rotation);

            await SuspendDungeon();
            if (!ValidateResume())
                return Dungeon.Empty;
        }

        if (cqc != null)
            _entManager.EnsureComponent<ExpeditionPracticeComponent>(_gridUid).Areas.AddRange(plan.Roofs);
        if (plan.PatrolRoute is { } route)
            _entManager.EnsureComponent<ExpeditionRoadsComponent>(_gridUid).Routes.Add(route);

        if (raid != null && district != null)
        {
            _districtChart = plan.Chart;
            var gridTransform = _xformQuery.Comp(_gridUid);
            if (gridTransform.MapUid == _gridUid)
                _entManager.System<DistrictWeatherSystem>().Schedule(_gridUid, raid, biome?.Winter == true);

            var squads = _entManager.System<ExpeditionSquadSystem>();
            var roads = _entManager.GetComponent<ExpeditionRoadsComponent>(_gridUid);
            roads.ShopStops = plan.ShopStops;
            roads.IndoorChance = shared?.IndoorChance ?? 0;
            foreach (var side in new[] { Direction.West, Direction.East, Direction.North, Direction.South })
            {
                var patrol = side switch
                {
                    Direction.West => raid.WestPatrol,
                    Direction.East => raid.EastPatrol,
                    Direction.North => raid.NorthPatrol,
                    _ => raid.SouthPatrol,
                };
                var path = plan.CityRoute(side, district.PatrolStep);
                roads.Routes.Add(path);
                roads.Approaches.Add((side, path));
                var replaced = false;
                if (shared != null && side != Direction.East)
                {
                    var region = side switch
                    {
                        Direction.North => DistrictOrders.North,
                        Direction.South => DistrictOrders.South,
                        _ => DistrictOrders.Warehouse,
                    };
                    foreach (var (order, contract) in _contracts)
                    {
                        if ((order & region) == 0 || (contract.Risks & (DistrictRisk.Reinforced | DistrictRisk.EliteDetail)) == 0)
                            continue;
                        var elite = (contract.Risks & DistrictRisk.EliteDetail) != 0;
                        var guards = elite ? shared.Risks.Elite : shared.Risks.Guards;
                        if (squads.GuardPost(_gridUid, _grid, contract.Tile, guards) is not { } post)
                        {
                            var failed = elite ? DistrictRisk.EliteDetail : DistrictRisk.Reinforced;
                            contract.Risks &= ~failed;
                            contract.Reward -= (int) ((long) shared.ContractRewards[order] * shared.Risks.Bonuses[failed] / 100);
                            continue;
                        }
                        await squads.SpawnDistrictPatrol(_gridUid, _grid, [post], guards, SuspendDungeon);
                        if (!ValidateResume())
                            return Dungeon.Empty;
                        replaced = elite;
                    }
                }
                if (!replaced)
                    await squads.SpawnDistrictPatrol(_gridUid, _grid, path, patrol, SuspendDungeon);
                await SuspendDungeon();
                if (!ValidateResume())
                    return Dungeon.Empty;
            }

            if (plan.PatrolRoute is { Count: > 0 } outskirts && raid.Wanderers.Count > 0)
            {
                var start = random.Next(outskirts.Count);
                var indoors = Math.Min(shared?.IndoorWanderers ?? 0, Math.Min(roads.ShopStops.Count, raid.Wanderers.Count));
                var firstShop = indoors > 0 ? random.Next(roads.ShopStops.Count) : 0;
                var outside = raid.Wanderers.Count - indoors;
                for (var i = 0; i < raid.Wanderers.Count; i++)
                {
                    var tile = i < outside
                        ? outskirts[(start + i * outskirts.Count / outside) % outskirts.Count]
                        : roads.ShopStops[(firstShop + (i - outside) * roads.ShopStops.Count / indoors) % roads.ShopStops.Count].Inside;
                    _entManager.SpawnAtPosition(raid.Wanderers[i], _maps.GridTileToLocal(_gridUid, _grid, tile));
                    await SuspendDungeon();
                    if (!ValidateResume())
                        return Dungeon.Empty;
                }
            }
        }

        if (storeys != null && shared != null && !await GenerateLevels(storeys, style, shared, lootRandom))
            return Dungeon.Empty;

        return plan.Dungeon;
    }
}
