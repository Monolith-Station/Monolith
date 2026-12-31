using System.IO;
using System.Linq;
using Content.IntegrationTests.Pair;
using Content.Server._Mono.Sector.Control;
using Content.Server._Mono.Sector.Depot;
using Content.Server._Mono.Sector.Drydock;
using Content.Server._Mono.Sector.Persistence;
using Content.Server._NF.PublicTransit;
using Content.Server.Atmos.Components;
using Content.Server.Body.Components;
using Content.Server.Body.Systems;
using Content.Server.CartridgeLoader;
using Content.Server.Construction.Components;
using Content.Server.Database;
using Content.Server.DeviceNetwork.Systems;
using Content.Server.Doors.Systems;
using Content.Server.GameTicking;
using Content.Server.KillTracking;
using Content.Server.Lathe;
using Content.Server.Mind;
using Content.Server.NameIdentifier;
using Content.Server.Players.PlayTimeTracking;
using Content.Server.Power.EntitySystems;
using Content.Server.Shuttles.Systems;
using Content.Server.Speech.Components;
using Content.Server.StationRecords.Components;
using Content.Server.Telephone;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.Body;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared._Mono.Sector.UI;
using Content.Shared._Mono.Traits.Physical;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Body.Organ;
using Content.Shared.CartridgeLoader;
using Content.Shared.CCVar;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Construction.Components;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Instruments;
using Content.Shared.Inventory;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Lathe;
using Content.Shared.MagicMirror;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.NameIdentifier;
using Content.Shared.Nutrition.Components;
using Content.Shared.PDA;
using Content.Shared.Power;
using Content.Shared.Preferences;
using Content.Shared.Research.Prototypes;
using Content.Shared.Shuttles.Components;
using Content.Shared.SmartFridge;
using Content.Shared.Station;
using Content.Shared.StationRecords;
using Content.Shared.StatusEffect;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Store.Components;
using Content.Shared.Telephone;
using Content.Shared.Timing;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Asynchronous;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class SectorPoiPersistenceTest
{
    private static StationConfig StartPoi(TestPair pair, TestMapData map, StationConfig station = null)
    {
        var server = pair.Server;
        station ??= new StationConfig();
        station.gridComponents.Add("PersistentPoi", new(new PersistentPoiComponent
        {
            PersistenceKey = Guid.NewGuid().ToString("N"),
            PersistGrid = true,
        }));
        station.gridComponents.Add("StrategicOutpost", new(new StrategicOutpostComponent()));

        server.EntMan.EventBus.RaiseEvent(EventSource.Local, new LoadingMapsEvent([]));
        server.EntMan.AddComponents(map.Grid, station.gridComponents);
        server.System<SharedMapSystem>().InitializeMap(map.MapId);
        return station;
    }

    private static EntityUid Place(TestPair pair, TestMapData map, string prototype, int x)
    {
        var server = pair.Server;
        var maps = server.System<SharedMapSystem>();
        var tile = new Vector2i(x, 0);
        maps.SetTile(map.Grid, tile, map.Tile.Tile);
        var uid = server.EntMan.SpawnAttachedTo(prototype, maps.GridTileToLocal(map.Grid, map.Grid.Comp, tile));
        if (!server.EntMan.GetComponent<TransformComponent>(uid).Anchored)
            Assert.That(server.System<SharedTransformSystem>().AnchorEntity(uid), Is.True);
        return uid;
    }

    private static void SavePoi(TestPair pair)
    {
        pair.Server.EntMan.EventBus.RaiseEvent(EventSource.Local,
            new GameRunLevelChangedEvent(GameRunLevel.InRound, GameRunLevel.PostRound));
        pair.Server.System<SectorPoiPersistenceSystem>().Flush();
    }

    private static Entity<MapGridComponent> ReloadPoi(TestPair pair, TestMapData map, StationConfig station)
    {
        var server = pair.Server;
        var maps = server.System<SharedMapSystem>();
        var persistence = server.System<SectorPoiPersistenceSystem>();
        maps.DeleteMap(map.MapId);
        server.EntMan.EventBus.RaiseEvent(EventSource.Local, new LoadingMapsEvent([]));
        maps.CreateMap(out var nextMap, runMapInit: false);
        Assert.That(persistence.TryLoadGrid(nextMap, station, default, default, out var grid), Is.True);
        server.EntMan.AddComponents(grid.Value, station.gridComponents);
        maps.InitializeMap(nextMap);
        return grid.Value;
    }

    [Test]
    public async Task RestoresInstalledPartsWithoutRefillingStorage()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var containers = server.System<SharedContainerSystem>();
        var doors = server.System<DoorSystem>();
        var readers = server.System<AccessReaderSystem>();

        await server.WaitAssertion(() =>
        {
            var station = StartPoi(pair, map);
            EntityUid Part(EntityUid owner, string slot) => containers.GetContainer(owner, slot).ContainedEntities.Single();

            Place(pair, map, "AirlockGlass", 0);
            Place(pair, map, "AirlockHeavyUSSPLocked", 1);
            var custom = Place(pair, map, "Windoor", 2);
            entities.DeleteEntity(Part(custom, "board"));
            Assert.That(entities.TrySpawnInContainer("DoorElectronicsExternal", custom, "board", out _), Is.True);
            var board = Part(custom, "board");
            var reader = entities.GetComponent<AccessReaderComponent>(board);
            readers.SetAccesses(board, reader, ["USSP"]);
            reader.LoggingDisabled = true;

            var empty = Place(pair, map, "Airlock", 3);
            entities.DeleteEntity(Part(empty, "board"));
            var locker = Place(pair, map, "SuitStorageCE", 4);
            Assert.That(containers.GetContainer(locker, "entity_storage").Count, Is.Positive);
            var cleared = Part(Place(pair, map, "AirlockHeavyUSSPLocked", 5), "board");
            readers.SetAccesses(cleared, entities.GetComponent<AccessReaderComponent>(cleared), []);
            var intercom = Place(pair, map, "IntercomCommon", 6);
            Assert.That(containers.GetContainer(intercom, "key_slots").Count, Is.Positive);
            var substation = Place(pair, map, "SubstationWallBasic", 7);
            entities.DeleteEntity(Part(substation, "powercell"));
            Assert.That(entities.TrySpawnInContainer("PowerCellMedium", substation, "powercell", out _), Is.True);
            server.System<BatterySystem>().SetCharge(Part(substation, "powercell"), 42);
            var machine = entities.GetComponent<MachineComponent>(Place(pair, map, "CentrifugeLatheMini", 8));
            entities.DeleteEntity(machine.BoardContainer.ContainedEntities.Single());
            var remaining = machine.PartContainer.Count;
            var computer = Place(pair, map, "ComputerTabletopStationRecords", 9);
            entities.DeleteEntity(Part(computer, "board"));

            SavePoi(pair);
            var grid = ReloadPoi(pair, map, station);
            EntityUid Restored(int x) => maps.GetAnchoredEntities(grid, new Vector2i(x, 0)).Single();

            var user = entities.SpawnAttachedTo(null, maps.GridTileToLocal(grid, grid.Comp, Vector2i.Zero));
            var airlock = Restored(0);
            var power = new PowerChangedEvent(true, 20f);
            entities.EventBus.RaiseLocalEvent(airlock, ref power);
            Assert.That(doors.TryOpen(airlock, user: user), Is.True);

            var locked = Restored(1);
            var windoor = Restored(2);
            var installed = Part(windoor, "board");
            Assert.That(entities.GetComponent<MetaDataComponent>(installed).EntityPrototype!.ID, Is.EqualTo("DoorElectronicsExternal"));
            Assert.That(entities.GetComponent<AccessReaderComponent>(installed).LoggingDisabled, Is.True);
            Assert.That(doors.HasAccess(locked, user), Is.False);
            Assert.That(doors.HasAccess(windoor, user), Is.False);
            Assert.That(doors.HasAccess(Restored(5), user), Is.True);
            entities.AddComponent<AccessComponent>(user);
            Assert.That(server.System<SharedAccessSystem>().TrySetTags(user, ["USSP"]), Is.True);
            Assert.That(doors.HasAccess(locked, user), Is.True);
            Assert.That(doors.HasAccess(windoor, user), Is.True);

            var boardless = Restored(3);
            Assert.That(containers.GetContainer(boardless, "board").Count, Is.Zero);
            Assert.That(doors.HasAccess(boardless, user), Is.False);
            Assert.That(containers.GetContainer(Restored(4), "entity_storage").Count, Is.Zero);
            var radio = Restored(6);
            var radioBoard = Part(radio, "board");
            Assert.That(entities.GetComponent<MetaDataComponent>(radioBoard).EntityPrototype!.ID, Is.EqualTo("IntercomElectronics"));
            Assert.That(containers.GetContainer(radio, "key_slots").Count, Is.Zero);
            var cell = Part(Restored(7), "powercell");
            Assert.That(entities.GetComponent<MetaDataComponent>(cell).EntityPrototype!.ID, Is.EqualTo("PowerCellMedium"));
            var charge = new GetChargeEvent();
            entities.EventBus.RaiseLocalEvent(cell, ref charge);
            Assert.That(charge.CurrentCharge, Is.EqualTo(42));
            var restored = entities.GetComponent<MachineComponent>(Restored(8));
            Assert.That(restored.PartContainer.Count, Is.EqualTo(remaining));
            Assert.That(restored.BoardContainer.Count, Is.Zero);
            Assert.That(containers.GetContainer(Restored(9), "board").Count, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WakeAndAlternateJobRespectPlaytime()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true, InLobby = true, Map = "NFDev" });
        var server = pair.Server;
        var ticker = server.System<GameTicker>();
        var timers = server.System<PlayTimeTrackingSystem>();
        var player = pair.Player!;
        await server.WaitPost(() => ticker.StartRound(true));
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(CCVars.GameRoleTimers, true);
            Assert.That(timers.IsAllowed(player, "Contractor"), Is.True);
            Assert.That(timers.IsAllowed(player, "MdMedic"), Is.False);
            Assert.That(ticker.CanWake(player, "Contractor"), Is.True);
            Assert.That(ticker.CanWake(player, "Contractor", equipping: true), Is.True);
            Assert.That(ticker.CanWake(player, "MdMedic"), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WornHelmetStaysLinkedAcrossCryo()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var inventory = server.System<InventorySystem>();
        var clothing = server.System<ToggleableClothingSystem>();
        var snapshots = server.System<CharacterSnapshotSystem>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            entities.EnsureComponent<KillTrackerComponent>(body);
            ProtoId<DamageTypePrototype> damageType = "Blunt";
            var blunt = server.ProtoMan.Index(damageType);
            server.System<DamageableSystem>().TryChangeDamage(body, new DamageSpecifier(blunt, 5), true);
            var damage = entities.GetComponent<DamageableComponent>(body).TotalDamage;
            Assert.That(damage > 0);
            Assert.That(entities.GetComponent<KillTrackerComponent>(body).LifetimeDamage, Is.Not.Empty);
            Assert.That(server.System<BloodstreamSystem>().TryModifyBleedAmount(body, 2));
            var bleed = entities.GetComponent<BloodstreamComponent>(body).BleedAmount;
            var suit = entities.SpawnAttachedTo("ClothingOuterHardsuitViperGroupStandard", map.GridCoords);
            EntityUid Helmet(EntityUid owner) => clothing.GetAttachedClothingsList(owner)!.Single(uid =>
                entities.GetComponent<MetaDataComponent>(uid).EntityPrototype!.ID == "ClothingHeadHelmetHardsuitViperGroupStandard");
            var helmet = Helmet(suit);
            Assert.That(inventory.TryEquip(body, suit, "outerClothing", force: true), Is.True);
            Assert.That(inventory.TryEquip(body, helmet, "head", force: true), Is.True);
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out _, out _));
            entities.DeleteEntity(body);
            Assert.That(snapshots.TryStage(payload, out var staged));
            var restored = staged!.Body;
            Assert.That(entities.GetComponent<KillTrackerComponent>(restored).LifetimeDamage, Is.Empty);
            Assert.That(entities.GetComponent<DamageableComponent>(restored).TotalDamage, Is.EqualTo(damage));
            Assert.That(entities.GetComponent<BloodstreamComponent>(restored).BleedAmount, Is.EqualTo(bleed));
            Assert.That(inventory.TryGetSlotEntity(restored, "outerClothing", out var worn), Is.True);
            Assert.That(inventory.TryGetSlotEntity(restored, "head", out var head), Is.True);
            Assert.That(Helmet(worn!.Value), Is.EqualTo(head));
            server.System<SharedTransformSystem>().SetCoordinates(restored, map.GridCoords);
            Assert.That(inventory.TryUnequip(restored, "head", force: true));
            Assert.That(entities.GetComponent<TransformComponent>(head!.Value).ParentUid, Is.EqualTo(worn.Value));
            entities.DeleteEntity(restored);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CryoRestoresEquippedPdaAndBackpack()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var inventory = server.System<InventorySystem>();
        var snapshots = server.System<CharacterSnapshotSystem>();
        var programs = server.System<CartridgeLoaderSystem>();
        await server.WaitAssertion(() =>
        {
            EntityUid Slot(EntityUid owner, string name)
            {
                Assert.That(inventory.TryGetSlotEntity(owner, name, out var item));
                return item!.Value;
            }
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            server.System<SharedStationSpawningSystem>().EquipStartingGear(body, "PDVTarkhanGear");
            var bag = Slot(body, "back");
            var tool = entities.SpawnAttachedTo("Crowbar", map.GridCoords);
            Assert.That(server.System<SharedStorageSystem>().Insert(bag, tool, out _));
            var location = entities.GetComponent<StorageComponent>(bag).StoredItems[tool];
            var pda = Slot(body, "id");
            var original = entities.GetComponent<PdaComponent>(pda);
            original.OwnerName = "invalid";
            original.PdaOwner = body;
            var installed = programs.GetInstalled(pda).Select(uid => entities.GetComponent<CartridgeComponent>(uid).InstallationStatus).ToArray();
            Assert.That(installed, Is.Not.Empty);
            var network = server.System<DeviceNetworkSystem>();
            var liveDevice = entities.GetComponent<DeviceNetworkComponent>(pda);
            Assert.That(network.IsDeviceConnected(pda, liveDevice));
            var catalog = entities.EntityQuery<StoreComponent>().Single().FullListingsCatalog;
            var listing = catalog.First();
            listing.PurchaseAmount = 2;
            listing.AddCostModifier("test", new() { ["Telecrystal"] = 1 });
            listing.ProductActionEntity = tool;
            var count = catalog.Count;
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "PDVTarkhan", out var payload, out _, out _));
            Assert.That(catalog.Count, Is.EqualTo(count));
            Assert.That(network.IsDeviceConnected(pda, liveDevice));
            entities.DeleteEntity(body);
            Assert.That(snapshots.TryStage(payload, out var staged));
            var restored = staged!.Body;
            snapshots.Activate(staged);
            var id = Slot(restored, "id");
            Assert.That(network.IsDeviceConnected(id, entities.GetComponent<DeviceNetworkComponent>(id)));
            var device = entities.GetComponent<PdaComponent>(id);
            Assert.That(device.PdaOwner, Is.EqualTo(restored));
            Assert.That(device.OwnerName, Is.EqualTo("invalid"));
            Assert.That(server.System<SharedIdCardSystem>().TryGetIdCard(id, out var card));
            Assert.That(card.Owner, Is.EqualTo(device.IdSlot.Item));
            Assert.That(programs.GetInstalled(id).Select(uid => entities.GetComponent<CartridgeComponent>(uid).InstallationStatus), Is.EqualTo(installed));
            var storage = entities.GetComponent<StorageComponent>(Slot(restored, "back"));
            var saved = storage.Container.ContainedEntities.Single(uid => entities.GetComponent<MetaDataComponent>(uid).EntityPrototype!.ID == "Crowbar");
            Assert.That(storage.StoredItems[saved], Is.EqualTo(location));
            var listings = staged.Members.Where(uid => entities.HasComponent<StoreComponent>(uid))
                .Select(uid => entities.GetComponent<StoreComponent>(uid)).Single().FullListingsCatalog;
            Assert.That(listings.Count, Is.EqualTo(count));
            var changed = listings.Single(entry => entry.ID == listing.ID);
            Assert.That(changed.PurchaseAmount, Is.EqualTo(2));
            Assert.That(changed.CostModifiersBySourceId["test"]["Telecrystal"], Is.EqualTo(listing.CostModifiersBySourceId["test"]["Telecrystal"]));
            Assert.That(changed.ProductActionEntity, Is.EqualTo(saved));
            Assert.That(changed.Categories, Is.EquivalentTo(listing.Categories));
            entities.DeleteEntity(restored);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CryoRejectsBrokenGearButCanResetRuntimeState()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var hands = server.System<SharedHandsSystem>();
        var snapshots = server.System<CharacterSnapshotSystem>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var tool = entities.SpawnAttachedTo("Crowbar", map.GridCoords);
            Assert.That(hands.TryPickup(body, tool));
            var cache = entities.AddComponent<SmartFridgeComponent>(tool);
            cache.ContainedEntries.Add(new SmartFridgeEntry("test"), []);
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out _, out var failed), Is.False);
            Assert.That(failed, Is.EqualTo(tool));
            Assert.That(payload, Is.Empty);
            Assert.That(hands.TryGetActiveItem(body, out var original));
            Assert.That(original, Is.EqualTo(tool));
            Assert.That(cache.ContainedEntries, Has.Count.EqualTo(1));

            ProtoId<CharacterPersistenceRulesPrototype> ruleId = "Default";
            var rules = server.ProtoMan.Index(ruleId);
            Assert.That(rules.Reinitialize.Add("SmartFridge"));
            try
            {
                Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out payload, out _, out _));
                Assert.That(snapshots.TryStage(payload, out var staged));
                Assert.That(hands.TryGetActiveItem(staged!.Body, out var restored));
                Assert.That(entities.GetComponent<SmartFridgeComponent>(restored!.Value).ContainedEntries, Is.Empty);
                Assert.That(entities.GetComponent<MetaDataComponent>(restored.Value).EntityPrototype!.ID, Is.EqualTo("Crowbar"));
                snapshots.Discard(staged);
                Assert.That(cache.ContainedEntries, Has.Count.EqualTo(1));
            }
            finally
            {
                rules.Reinitialize.Remove("SmartFridge");
            }
            entities.DeleteEntity(body);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CryoRejectsBrokenLinksAndCleansFailedWake()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var snapshots = server.System<CharacterSnapshotSystem>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var tool = entities.SpawnAttachedTo("Crowbar", map.GridCoords);
            Assert.That(server.System<SharedHandsSystem>().TryPickup(body, tool));
            var virtualItem = entities.AddComponent<VirtualItemComponent>(tool);
            virtualItem.BlockingEntity = map.Grid;
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out _, out _, out var failed), Is.False);
            Assert.That(failed, Is.EqualTo(tool));
            entities.RemoveComponent<VirtualItemComponent>(tool);
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out var members, out _));
            snapshots.SetPaused(members, true);
            Assert.That(members.All(uid => entities.GetComponent<MetaDataComponent>(uid).EntityPaused));
            snapshots.SetPaused(members, false);
            Assert.That(members.All(uid => !entities.GetComponent<MetaDataComponent>(uid).EntityPaused));
            var count = entities.EntityCount;
            var missingParent = payload.Replace("parent: 1", "parent: 99999");
            Assert.That(missingParent, Is.Not.EqualTo(payload));
            Assert.That(snapshots.TryStage(missingParent, out _), Is.False);
            var badHand = payload.Replace("activeHand: ", "activeHand: missing-");
            Assert.That(badHand, Is.Not.EqualTo(payload));
            Assert.That(snapshots.TryStage(badHand, out _), Is.False);
            Assert.That(entities.EntityCount, Is.EqualTo(count));
            var versionTwo = payload.Replace("characterFormat: 3", "characterFormat: 2");
            Assert.That(versionTwo, Is.Not.EqualTo(payload));
            Assert.That(snapshots.TryStage(versionTwo, out var staged));
            snapshots.Discard(staged!);
            Assert.That(entities.EntityCount, Is.EqualTo(count));
            entities.DeleteEntity(body);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CryoPreservesOwnedNullspaceEquipment()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var snapshots = server.System<CharacterSnapshotSystem>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var organ = entities.SpawnAttachedTo("OrganChimeraLiver", map.GridCoords);
            entities.AddComponents(body, entities.GetComponent<OrganComponent>(organ).OnAdd!);
            var action = entities.GetComponent<ActionGunComponent>(body);
            Assert.That(action.Gun, Is.Not.Null);
            var gun = action.Gun!.Value;
            var nextFire = server.ResolveDependency<IGameTiming>().CurTime + TimeSpan.FromSeconds(5);
            entities.GetComponent<GunComponent>(gun).NextFire = nextFire;
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out var members, out _));
            Assert.That(members.Contains(gun));
            Assert.That(snapshots.TryStage(payload, out var staged));
            var restored = entities.GetComponent<ActionGunComponent>(staged!.Body).Gun;
            Assert.That(restored, Is.Not.Null.And.Not.EqualTo(gun));
            var restoredGun = entities.GetComponent<GunComponent>(restored!.Value);
            Assert.That(restoredGun.NextFire, Is.EqualTo(nextFire));
            Assert.That(restoredGun.FireRateModified, Is.Positive);
            snapshots.Discard(staged);
            Assert.That(entities.EntityExists(restored.Value), Is.False);
            Assert.That(entities.EntityExists(gun));
            entities.DeleteEntity(body);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CryoReadsLegacyBodyPayload()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var snapshots = server.System<CharacterSnapshotSystem>();
        var hands = server.System<SharedHandsSystem>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var item = entities.SpawnAttachedTo("Crowbar", map.GridCoords);
            Assert.That(hands.TryPickup(body, item));
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out _, out _));
            var stream = new YamlStream();
            stream.Load(new StringReader(payload));
            var data = (YamlMappingNode)stream.Documents.Single().RootNode;
            var groups = new YamlSequenceNode();
            foreach (YamlMappingNode member in (YamlSequenceNode)data["members"])
            {
                var node = new YamlMappingNode
                {
                    { "uid", member["uid"] },
                    { "custodyParent", member.Children.TryGetValue("parent", out var parent) ? parent : new YamlScalarNode("-1") },
                    { "components", member["components"] },
                };
                if (member.Children.TryGetValue("container", out var slot))
                    node.Add("custodyContainer", slot);
                foreach (var key in new[] { "missingComponents", "mapInit" })
                {
                    if (member.Children.TryGetValue(key, out var field))
                        node.Add(key, field);
                }
                groups.Add(new YamlMappingNode { { "proto", member["proto"] }, { "entities", new YamlSequenceNode(node) } });
            }
            var legacy = new YamlMappingNode
            {
                { "custodyJob", data["job"] }, { "custodyHands", data["hands"] },
                { "custodyActiveHand", data["activeHand"] }, { "entities", groups },
            };
            using var output = new StringWriter();
            new YamlStream(new YamlDocument(legacy)).Save(new YamlMappingFix(new Emitter(output)), false);
            Assert.That(snapshots.TryStage(output.ToString(), out var staged));
            Assert.That(staged!.Job, Is.EqualTo("Contractor"));
            Assert.That(hands.TryGetActiveItem(staged.Body, out var held));
            Assert.That(entities.GetComponent<MetaDataComponent>(held!.Value).EntityPrototype!.ID, Is.EqualTo("Crowbar"));
            snapshots.Discard(staged);
            entities.DeleteEntity(body);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CryoKeepsTraitEffectsAndModifiedProstheticsAcrossRepeatedWakes()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var snapshots = server.System<CharacterSnapshotSystem>();
        var thresholds = server.System<MobThresholdSystem>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var stamina = entities.GetComponent<StaminaComponent>(body);
            var initial = stamina.CritThreshold;
            var death = thresholds.GetThresholdForState(body, MobState.Dead);
            var lethargy = entities.AddComponent<LethargyComponent>(body);
            var will = entities.AddComponent<WillToLiveComponent>(body);
            entities.AddComponent<BionicLegsComponent>(body);
            entities.AddComponent<PrybarProstheticsComponent>(body);
            Assert.That(stamina.CritThreshold, Is.EqualTo(initial - lethargy.StaminaPenalty));
            var expected = (stamina.CritThreshold, stamina.Decay, stamina.Cooldown);
            var limbs = new[] { "SpeedLeftLeg", "SpeedRightLeg", "JawsOfLifeLeftArm", "JawsOfLifeRightArm" };
            foreach (var limb in limbs)
            {
                var part = server.System<BodySystem>().GetBodyChildren(body)
                    .Single(child => entities.GetComponent<MetaDataComponent>(child.Id).EntityPrototype?.ID == limb);
                server.System<MetaDataSystem>().SetEntityName(part.Id, "Modified " + limb);
            }
            for (var cycle = 0; cycle < 2; cycle++)
            {
                Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out _, out _));
                entities.DeleteEntity(body);
                Assert.That(snapshots.TryStage(payload, out var staged));
                snapshots.Activate(staged!);
                body = staged!.Body;
                stamina = entities.GetComponent<StaminaComponent>(body);
                Assert.That((stamina.CritThreshold, stamina.Decay, stamina.Cooldown), Is.EqualTo(expected));
                Assert.That(thresholds.GetThresholdForState(body, MobState.Dead), Is.EqualTo(death + will.DeadIncrease));
                foreach (var limb in limbs)
                {
                    var part = staged.Members.Select(uid => entities.GetComponent<MetaDataComponent>(uid))
                        .Single(meta => meta.EntityPrototype?.ID == limb);
                    Assert.That(part.EntityName, Is.EqualTo("Modified " + limb));
                }
            }
            entities.DeleteEntity(body);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CryoKeepsTemporaryEffectsAndDeferredDamage()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var snapshots = server.System<CharacterSnapshotSystem>();
        var effects = server.System<StatusEffectsSystem>();
        var clock = server.ResolveDependency<IGameTiming>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            const string key = "PressureImmunity";
            var duration = TimeSpan.FromSeconds(12);
            Assert.That(effects.TryAddStatusEffect<PressureImmunityComponent>(body, key, duration, false));
            var debt = entities.AddComponent<DeferredTraumaComponent>(body);
            ProtoId<DamageTypePrototype> blunt = "Blunt";
            debt.Debt = new DamageSpecifier(server.ProtoMan.Index(blunt), 15);
            debt.Stored = 15;
            debt.Remaining = 5;
            debt.Release = debt.NextTick = clock.CurTime + duration;
            debt.End = debt.Release + TimeSpan.FromSeconds(5);
            var thirst = entities.GetComponent<ThirstComponent>(body);
            var value = thirst.CurrentThirst;
            var decay = thirst.ActualDecayRate;
            Assert.That(decay, Is.Positive);
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out _, out _));
            entities.DeleteEntity(body);
            Assert.That(snapshots.TryStage(payload, out var staged));
            snapshots.Activate(staged!);
            var restored = staged!.Body;
            var pending = entities.GetComponent<DeferredTraumaComponent>(restored);
            Assert.That(pending.Debt.GetTotal(), Is.EqualTo(debt.Stored));
            Assert.That(pending.Remaining, Is.EqualTo(5));
            Assert.That(pending.NextTick - clock.CurTime, Is.EqualTo(duration));
            Assert.That(pending.End - pending.Release, Is.EqualTo(TimeSpan.FromSeconds(5)));
            thirst = entities.GetComponent<ThirstComponent>(restored);
            Assert.That(thirst.ActualDecayRate, Is.EqualTo(decay));
            Assert.That(thirst.CurrentThirst, Is.EqualTo(value));
            Assert.That(entities.HasComponent<PressureImmunityComponent>(restored));
            Assert.That(effects.TryGetTime(restored, key, out var interval));
            Assert.That(interval!.Value.Item2 - clock.CurTime, Is.EqualTo(duration));
            Assert.That(effects.TryRemoveStatusEffect(restored, key));
            Assert.That(entities.HasComponent<PressureImmunityComponent>(restored), Is.False);
            snapshots.Discard(staged);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CryoRestoresWieldMovementPenalty()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var snapshots = server.System<CharacterSnapshotSystem>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var gun = entities.SpawnAttachedTo("WeaponAMRShenzhen", map.GridCoords);
            Assert.That(server.System<SharedHandsSystem>().TryPickup(body, gun));
            var movement = entities.GetComponent<MovementSpeedModifierComponent>(body);
            var unarmed = movement.CurrentSprintSpeed;
            Assert.That(server.System<SharedWieldableSystem>().TryWield(gun, entities.GetComponent<WieldableComponent>(gun), body));
            var speed = movement.CurrentSprintSpeed;
            Assert.That(speed, Is.LessThan(unarmed));
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out _, out _));
            entities.DeleteEntity(body);
            Assert.That(snapshots.TryStage(payload, out var staged));
            snapshots.Activate(staged!);
            Assert.That(entities.GetComponent<MovementSpeedModifierComponent>(staged!.Body).CurrentSprintSpeed, Is.EqualTo(speed));
            snapshots.Discard(staged);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CryoReservesIdentifiersOnlyOnActivation()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var snapshots = server.System<CharacterSnapshotSystem>();
        var identifiers = server.System<NameIdentifierSystem>();
        var hands = server.System<SharedHandsSystem>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var item = entities.SpawnAttachedTo("MMI", map.GridCoords);
            Assert.That(hands.TryPickup(body, item));
            var original = entities.GetComponent<NameIdentifierComponent>(item);
            var free = identifiers.CurrentIds[original.Group];
            var count = free.Count;
            Assert.That(free, Does.Not.Contain(original.Identifier));
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out _, out _));
            Assert.That(snapshots.TryStage(payload, out var copy));
            snapshots.Discard(copy!);
            Assert.That(free.Count, Is.EqualTo(count));
            Assert.That(free, Does.Not.Contain(original.Identifier));
            Assert.That(snapshots.TryStage(payload, out var staged));
            snapshots.Activate(staged!);
            Assert.That(hands.TryGetActiveItem(staged!.Body, out var held));
            var restored = entities.GetComponent<NameIdentifierComponent>(held!.Value);
            Assert.That(restored.Identifier, Is.Not.EqualTo(original.Identifier));
            Assert.That(free, Does.Not.Contain(restored.Identifier));
            Assert.That(free.Count, Is.EqualTo(count - 1));
            snapshots.Discard(staged);
            entities.DeleteEntity(body);
            Assert.That(free.Count, Is.EqualTo(count + 1));
            Assert.That(free.Distinct().Count(), Is.EqualTo(free.Count));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CryoKeepsEmptyChambersAndCooldowns()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var snapshots = server.System<CharacterSnapshotSystem>();
        var hands = server.System<SharedHandsSystem>();
        var delay = server.System<UseDelaySystem>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var gun = entities.SpawnAttachedTo("WeaponRevolverInspector", map.GridCoords);
            Assert.That(hands.TryPickup(body, gun));
            var cylinder = entities.GetComponent<RevolverAmmoProviderComponent>(gun);
            cylinder.Chambers[0] = null;
            cylinder.Chambers[1] = false;
            var use = entities.EnsureComponent<UseDelayComponent>(gun);
            Assert.That(delay.SetLength((gun, use), TimeSpan.FromSeconds(3)));
            Assert.That(delay.TryResetDelay((gun, use)));
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out _, out _));
            Assert.That(snapshots.TryStage(payload, out var staged));
            Assert.That(hands.TryGetActiveItem(staged!.Body, out var held));
            var restored = held!.Value;
            Assert.That(entities.GetComponent<RevolverAmmoProviderComponent>(restored).Chambers, Is.EqualTo(cylinder.Chambers));
            Assert.That(delay.TryGetDelayInfo((restored, entities.GetComponent<UseDelayComponent>(restored)), out var info));
            Assert.That(info!.Length, Is.EqualTo(TimeSpan.FromSeconds(3)));
            Assert.That(info.EndTime - info.StartTime, Is.EqualTo(info.Length).Within(TimeSpan.FromTicks(2)));
            snapshots.Discard(staged);
            entities.DeleteEntity(body);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WakeReconcilesInterruptedMindAndSessionAttachment()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var session = server.PlayerMan.GetSessionById(pair.Client.User!.Value);
        var snapshots = server.System<CharacterSnapshotSystem>();
        var custody = server.System<SectorCharacterCustodySystem>();
        var minds = server.System<MindSystem>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out _, out _));
            entities.DeleteEntity(body);
            foreach (var attached in new[] { false, true })
            {
                Assert.That(snapshots.TryStage(payload, out var failed));
                var abandoned = minds.CreateMind(session.UserId);
                if (attached)
                    Assert.That(server.PlayerMan.SetAttachedEntity(session, failed!.Body));
                Assert.That(custody.ResolveAttachment(session, failed!, abandoned.Owner),
                    Is.EqualTo(SectorPoiPersistenceSystem.DeliveryResult.Discarded));
                Assert.That(session.AttachedEntity, Is.Null);
                Assert.That(minds.GetMind(session.UserId), Is.Null);
                Assert.That(entities.EntityExists(abandoned.Owner), Is.False);
                Assert.That(failed!.Members.Any(uid => entities.EntityExists(uid)), Is.False);
            }
            Assert.That(snapshots.TryStage(payload, out var staged));
            Assert.That(server.PlayerMan.SetAttachedEntity(session, staged!.Body));
            Assert.That(custody.ResolveAttachment(session, staged, EntityUid.Invalid),
                Is.EqualTo(SectorPoiPersistenceSystem.DeliveryResult.Uncertain));
            Assert.That(entities.EntityExists(staged.Body));
            Assert.That(server.PlayerMan.SetAttachedEntity(session, null));
            var mind = minds.CreateMind(session.UserId);
            minds.TransferTo(mind, staged.Body);
            Assert.That(server.PlayerMan.SetAttachedEntity(session, null));
            Assert.That(custody.ResolveAttachment(session, staged, mind.Owner),
                Is.EqualTo(SectorPoiPersistenceSystem.DeliveryResult.Uncertain));
            Assert.That(minds.GetMind(staged.Body), Is.EqualTo(mind.Owner));
            Assert.That(server.PlayerMan.SetAttachedEntity(session, staged.Body));
            Assert.That(custody.ResolveAttachment(session, staged, mind.Owner),
                Is.EqualTo(SectorPoiPersistenceSystem.DeliveryResult.Delivered));
            Assert.That(session.AttachedEntity, Is.EqualTo(staged.Body));
            minds.WipeMind(mind.Owner);
            snapshots.Discard(staged);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OccupiedPodStaysReservedUntilWake()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true, DummyTicker = false });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var persistence = server.System<SectorPoiPersistenceSystem>();
        var maps = server.System<SharedMapSystem>();
        var hands = server.System<SharedHandsSystem>();
        var db = server.ResolveDependency<IServerDbManager>();
        var tasks = server.ResolveDependency<ITaskManager>();

        T Finish<T>(Task<T> task)
        {
            tasks.BlockWaitOnTask(task);
            return task.GetAwaiter().GetResult();
        }

        await server.WaitAssertion(() =>
        {
            var station = StartPoi(pair, map);
            var account = new NetUserId(Guid.NewGuid());
            var profile = HumanoidCharacterProfile.DefaultWithSpecies("Human").WithCompany("HorizonEnergy");
            Finish(db.InitPrefsAsync(account, profile, default));
            var outpost = entities.GetComponent<StrategicOutpostComponent>(map.Grid);
            outpost.Owner = profile.Company;
            outpost.Control = SectorControl.Controlled;
            var pod = Place(pair, map, "MachineCryoSleepPod", 0);
            var berth = entities.GetComponent<StoredBerthComponent>(pod);
            Place(pair, map, "MachineCryoSleepPod", 1);
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var rifle = entities.SpawnAttachedTo("WeaponRifleAk", map.GridCoords);
            Assert.That(hands.TryPickup(body, rifle), Is.True);
            Assert.That(server.System<SharedWieldableSystem>().TryWield(rifle, entities.GetComponent<WieldableComponent>(rifle), body));
            var snapshots = server.System<CharacterSnapshotSystem>();
            Assert.That(snapshots.TryCapture(body, EntityUid.Invalid, "Contractor", out var payload, out _, out _));
            Assert.That(Finish(persistence.CheckBerthOccupancy(pod)), Is.Null);
            Assert.That(Finish(persistence.StoreOccupant(account, profile.CharacterKey, profile.Company, profile.Company,
                (pod, berth), payload, () => true, out _)), Is.True);

            var grid = ReloadPoi(pair, map, station);
            var stored = Finish(db.GetStoredCharacterAsync(account, profile.CharacterKey));
            Assert.That(stored, Is.Not.Null);
            var target = persistence.FindReturnBerth(stored!);
            Assert.That(target, Is.Not.Null);
            var other = maps.GetAnchoredEntities(grid, new Vector2i(1, 0)).Single();
            Assert.That(Finish(persistence.CheckBerthOccupancy(other)), Is.Null);
            const string occupied = "strategic-sleep-block-occupied";
            Assert.That(Finish(persistence.CheckBerthOccupancy(target!.Berth)), Is.EqualTo(occupied));
            var claim = new CharacterClaim(account, stored!, Guid.NewGuid(), 1);
            var saved = Finish(db.ClaimCharacterAsync(claim));
            Assert.That(saved, Is.Not.Null);
            Assert.That(Finish(persistence.CheckBerthOccupancy(target.Berth)), Is.EqualTo(occupied));
            Assert.That(snapshots.TryStage(saved!, out var staged));
            Assert.That(staged!.Job, Is.EqualTo("Contractor"));
            var restored = staged.Body;
            Assert.That(hands.TryGetActiveItem(restored, out var held), Is.True);
            Assert.That(entities.GetComponent<MetaDataComponent>(held!.Value).EntityPrototype!.ID, Is.EqualTo("WeaponRifleAk"));
            Assert.That(entities.GetComponent<GunComponent>(held.Value).Holder, Is.EqualTo(restored));
            var offhand = hands.EnumerateHands(restored).Single(hand => hand.HeldEntity != held).HeldEntity;
            Assert.That(entities.GetComponent<VirtualItemComponent>(offhand!.Value).BlockingEntity, Is.EqualTo(held.Value));
            foreach (var canAttach in new[] { false, true })
            {
                var checks = 0;
                var result = Finish(persistence.DeliverBody(claim, () => ++checks == 1 || canAttach, ready =>
                {
                    Assert.That(ready, Is.EqualTo(canAttach));
                    snapshots.Discard(staged!);
                    return SectorPoiPersistenceSystem.DeliveryResult.Discarded;
                }));
                Assert.That(result, Is.EqualTo(SectorPoiPersistenceSystem.DeliveryResult.Discarded));
                Assert.That(staged!.Members.Any(uid => entities.EntityExists(uid)), Is.False);
                stored = Finish(db.GetStoredCharacterAsync(account, profile.CharacterKey));
                Assert.That(stored!.State, Is.EqualTo("stored"));
                claim = new CharacterClaim(account, stored, Guid.NewGuid(), 1);
                Assert.That(Finish(db.ClaimCharacterAsync(claim)), Is.EqualTo(saved));
                Assert.That(snapshots.TryStage(saved!, out staged));
            }
            var attempts = 0;
            Assert.That(Finish(persistence.DeliverBody(claim, () => ++attempts == 1, ready =>
                ready ? SectorPoiPersistenceSystem.DeliveryResult.Delivered : SectorPoiPersistenceSystem.DeliveryResult.Uncertain)),
                Is.EqualTo(SectorPoiPersistenceSystem.DeliveryResult.Uncertain));
            Assert.That(Finish(db.GetStoredCharacterAsync(account, profile.CharacterKey))!.State, Is.EqualTo("handoff"));
            Assert.That(Finish(db.ClaimCharacterAsync(new CharacterClaim(account, stored, Guid.NewGuid(), 1))), Is.Null);
            Assert.That(Finish(persistence.CheckBerthOccupancy(target.Berth)), Is.EqualTo(occupied));
            Assert.That(Finish(db.AdvanceClaimAsync(claim, ClaimStep.Complete)), Is.True);
            Assert.That(Finish(persistence.CheckBerthOccupancy(target.Berth)), Is.Null);
            snapshots.Discard(staged!);
            maps.DeleteMap(server.Transform(grid).MapID);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RestoresReactorCellsWithoutRefillingEmptySlots()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        await server.WaitAssertion(() =>
        {
            var station = StartPoi(pair, map);
            for (var x = -2; x <= 7; x++)
            for (var y = -2; y <= 2; y++)
                maps.SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);
            var host = Place(pair, map, "NuclearReactorNormal", 0);
            var normal = entities.GetComponent<NuclearReactorComponent>(host);
            var small = entities.GetComponent<NuclearReactorComponent>(Place(pair, map, "NuclearReactorSmall", 6));
            Array.Clear(normal.ComponentGrid);
            Array.Clear(small.ComponentGrid);
            var rod = entities.SpawnAttachedTo("UraniumReactorFuelRod", map.GridCoords);
            var fuel = new ReactorPartComponent(entities.GetComponent<ReactorPartComponent>(rod))
            {
                ProtoId = "UraniumReactorFuelRod",
                Temperature = 451,
                MeltHealth = 57,
            };
            entities.DeleteEntity(rod);
            normal.ComponentGrid[1, 5] = fuel;
            normal.ControlRodInsertion = 0.75f;
            Assert.That(entities.TrySpawnInContainer("UraniumReactorFuelRod", host, "part_slot", out var staged), Is.True);
            entities.GetComponent<ReactorPartComponent>(staged!.Value).MeltHealth = 74;
            SavePoi(pair);
            var grid = ReloadPoi(pair, map, station);
            NuclearReactorComponent Restored(int x) => entities.GetComponent<NuclearReactorComponent>(
                maps.GetAnchoredEntities(grid, new Vector2i(x, 0)).Single());
            var reactor = Restored(0);
            var stagedRod = server.System<SharedContainerSystem>().GetContainer(
                maps.GetAnchoredEntities(grid, Vector2i.Zero).Single(), "part_slot").ContainedEntities.Single();
            Assert.That(entities.GetComponent<ReactorPartComponent>(stagedRod).MeltHealth, Is.EqualTo(74));
            var restored = reactor.ComponentGrid[1, 5];
            Assert.That(restored?.ProtoId.Id, Is.EqualTo("UraniumReactorFuelRod"));
            Assert.That(restored!.Temperature, Is.EqualTo(451));
            Assert.That(restored.MeltHealth, Is.EqualTo(57));
            Assert.That(reactor.TemperatureGrid[1, 5], Is.EqualTo(451));
            Assert.That(reactor.ControlRodInsertion, Is.EqualTo(0.75f));
            Assert.That(reactor.VisualData.Keys, Is.EquivalentTo(new[] { new Vector2i(1, 5) }));
            Assert.That(reactor.ComponentGrid.OfType<ReactorPartComponent>().Count(), Is.EqualTo(1));
            Assert.That(Restored(6).ComponentGrid.OfType<ReactorPartComponent>(), Is.Empty);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CaptureChangesIffButKeepsDrydockLocks()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true, Connected = true });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var depot = server.System<StrategicDepotSystem>();
        var dock = server.System<DrydockSystem>();
        var shuttles = server.System<ShuttleSystem>();
        await server.WaitAssertion(() =>
        {
            var station = new StationConfig();
            station.gridComponents.Add("Drydock", new(new DrydockComponent { DeedPrototype = "ShuttleDeed" }));
            StartPoi(pair, map, station);
            var grid = map.Grid;
            var site = entities.GetComponent<StrategicOutpostComponent>(grid);
            var store = entities.GetComponent<DrydockComponent>(grid);
            ProtoId<CompanyPrototype> tsf = "TSF";
            ProtoId<CompanyPrototype> viper = "TheViperGroup";
            var tsfColor = server.ProtoMan.Index(tsf).Color;
            var viperColor = server.ProtoMan.Index(viper).Color;
            shuttles.SetIFFColor(grid, Color.Salmon);
            shuttles.SetIFFReadOnly(grid, true);
            depot.ResetClaim(site, tsf);
            Assert.That(shuttles.GetIFFColor(grid), Is.EqualTo(tsfColor));
            Assert.That(shuttles.GetIFFColor(grid, self: true), Is.EqualTo(IFFComponent.SelfColor));
            Place(pair, map, "ComputerStrategicDrydockTerminal", 0);
            store.StoredHulls.Add(new StoredHullRecord { Vessel = "Shiv", DepositorCompany = tsf, Security = DrydockSecurity.Company });
            store.StoredHulls.Add(new StoredHullRecord { Vessel = "Shiv", DepositorCompany = "FormerCompany", Security = DrydockSecurity.Company });
            depot.CompleteControlChange(grid, site, viper);
            Assert.That(shuttles.GetIFFColor(grid), Is.EqualTo(viperColor));
            SavePoi(pair);
            grid = ReloadPoi(pair, map, station);
            site = entities.GetComponent<StrategicOutpostComponent>(grid);
            store = entities.GetComponent<DrydockComponent>(grid);
            Assert.That(shuttles.GetIFFColor(grid), Is.EqualTo(viperColor));
            Assert.That(store.StoredHulls.Select(h => h.DepositorCompany?.Id), Is.EqualTo(new[] { tsf.Id, "FormerCompany" }));
            var maps = server.System<SharedMapSystem>();
            var terminal = maps.GetAnchoredEntities(grid, Vector2i.Zero).Single(entities.HasComponent<DrydockTerminalComponent>);
            var config = entities.GetComponent<DrydockTerminalComponent>(terminal);
            var actor = entities.SpawnAttachedTo("MobHuman", server.Transform(terminal).Coordinates);
            var company = entities.EnsureComponent<CompanyComponent>(actor);
            company.CompanyName = viper;
            server.PlayerMan.SetAttachedEntity(pair.Player!, actor);
            foreach (var hull in store.StoredHulls)
            {
                Assert.That(hull.Security, Is.EqualTo(DrydockSecurity.Company));
                Assert.That(dock.ChangeSecurity(config, grid, store, actor, hull.Id, (DrydockSecurityAction) 8), Is.EqualTo("drydock-security-denied"));
                Assert.That(dock.ChangeSecurity(config, grid, store, actor, hull.Id, DrydockSecurityAction.Remove), Is.EqualTo("drydock-security-denied"));
                Assert.That(dock.TryLaunchHull(grid, store, hull.Id, actor, grid, 0, Guid.Empty, out var error, out _), Is.False);
                Assert.That(error, Is.EqualTo("drydock-company-locked"));
            }
            depot.CompleteControlChange(grid, site, tsf, transfer: true);
            Assert.That(shuttles.GetIFFColor(grid), Is.EqualTo(tsfColor));
            company.CompanyName = tsf;
            Assert.That(dock.ChangeSecurity(config, grid, store, actor, store.StoredHulls[0].Id, DrydockSecurityAction.Remove), Is.Null);
            Assert.That(store.StoredHulls[0].Security, Is.EqualTo(DrydockSecurity.None));
            Assert.That(store.StoredHulls[1].Security, Is.EqualTo(DrydockSecurity.Company));
            depot.ResetClaim(site, null);
            Assert.That(shuttles.GetIFFColor(grid), Is.EqualTo(Color.Salmon));
            server.PlayerMan.SetAttachedEntity(pair.Player!, null);
            maps.DeleteMap(server.Transform(grid).MapID);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ControlAndCapacitySurviveRecaptureAndReload()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var depot = server.System<StrategicDepotSystem>();
        var control = server.System<StrategicControlSystem>();
        var transit = server.System<PublicTransitSystem>();
        await server.WaitAssertion(() =>
        {
            var station = new StationConfig();
            station.gridComponents.Add("Drydock", new(new DrydockComponent { DeedPrototype = "ShuttleDeed" }));
            station.gridComponents.Add("StrategicMaterialStorage", new(new StrategicMaterialStorageComponent()));
            StartPoi(pair, map, station);
            var grid = map.Grid;
            var site = entities.GetComponent<StrategicOutpostComponent>(grid);
            var actor = entities.SpawnAttachedTo(null, map.GridCoords);
            depot.ResetClaim(site, "TSF");
            site.ControlSince -= TimeSpan.FromHours(8);
            depot.ResetClaim(site, "TheViperGroup");
            Assert.That(depot.ControlSeconds(site), Is.Zero);
            site.ControlSince -= TimeSpan.FromHours(2);
            depot.ResetClaim(site, "TSF");
            Assert.That(depot.ControlSeconds(site), Is.EqualTo(28800));
            site.ControlSince -= TimeSpan.FromHours(4);
            site.Balance = 100_000_000;
            transit.SetBusStopOverride(grid, false);
            var plan = control.Survey(grid, site, default, out _);
            Assert.That(plan.Upgrades.Count, Is.EqualTo(5));
            var budget = 0;
            for (var i = 0; i < plan.Upgrades.Count; i++)
            {
                var offer = plan.Upgrades[i];
                var balance = site.Balance;
                budget += offer.Points;
                plan.Capacity = budget - 1;
                Assert.That(control.ChangeUpgrade(grid, site, actor, plan, i, false), Is.EqualTo("strategic-mount-budget"));
                plan.Capacity = budget;
                Assert.That(control.ChangeUpgrade(grid, site, actor, plan, i, false), Is.Null);
                Assert.That(site.Balance, Is.EqualTo(balance - offer.Price));
                Assert.That(plan.Used, Is.EqualTo(budget));
            }
            var purchase = new StrategicMountRequest { Machine = plan.Machines.Single(m => m.Prototype == "ComputerShipyardNfsd").Index };
            Assert.That(control.PlaceMachine(grid, site, actor, plan, purchase), Is.Null);
            var total = site.Balance;
            SavePoi(pair);
            grid = ReloadPoi(pair, map, station);
            site = entities.GetComponent<StrategicOutpostComponent>(grid);
            Assert.That(depot.ControlSeconds(site), Is.EqualTo(43200));
            Assert.That(site.ControlSeconds["TheViperGroup"], Is.EqualTo(7200));
            Assert.That(transit.GetBusStopOverride(grid), Is.False);
            var yard = maps.GetAnchoredEntities(grid, Vector2i.Zero).Single(entities.HasComponent<StrategicMachineComponent>);
            var binding = entities.GetComponent<StrategicMachineComponent>(yard);
            Assert.That(binding.Grid, Is.EqualTo(grid.Owner));
            Assert.That(binding.Company, Is.EqualTo("TSF"));
            Assert.That(entities.HasComponent<StrategicMovableEquipmentComponent>(yard), Is.True);
            var dock = entities.GetComponent<DrydockComponent>(grid);
            var material = entities.GetComponent<StrategicMaterialStorageComponent>(grid);
            Assert.That(dock.MaxStoredHulls, Is.EqualTo(9));
            Assert.That(dock.MaxPersonalHulls, Is.EqualTo(3));
            Assert.That(dock.MaxCompanyGuns, Is.EqualTo(125));
            Assert.That(dock.MaxPersonalGuns, Is.EqualTo(25));
            Assert.That(material.MaxUnits, Is.EqualTo(2500));
            plan = control.Survey(grid, site, default, out _);
            Assert.That(plan.Used, Is.EqualTo(budget));
            material.Materials["Steel"] = 2001;
            var index = plan.Upgrades.FindIndex(m => m.Kind == "materials");
            Assert.That(control.ChangeUpgrade(grid, site, yard, plan, index, true), Is.EqualTo("strategic-upgrade-in-use"));
            material.Materials.Clear();
            for (var i = 0; i < dock.MaxPersonalHulls; i++)
                dock.StoredHulls.Add(new StoredHullRecord { Personal = true, OwnerCkey = "pilot" });
            index = plan.Upgrades.FindIndex(m => m.Kind == "personal");
            Assert.That(control.ChangeUpgrade(grid, site, yard, plan, index, true), Is.EqualTo("strategic-upgrade-in-use"));
            dock.StoredHulls.Clear();
            for (var i = 0; i < dock.MaxStoredHulls; i++)
                dock.StoredHulls.Add(new StoredHullRecord());
            index = plan.Upgrades.FindIndex(m => m.Kind == "berths");
            Assert.That(control.ChangeUpgrade(grid, site, yard, plan, index, true), Is.EqualTo("strategic-upgrade-in-use"));
            dock.StoredHulls.Clear();
            var drydock = server.System<DrydockSystem>();
            var company = drydock.GetRack(dock.CompanyGuns)!;
            company.Guns.AddRange(Enumerable.Repeat(new LoadItem { Proto = "WeaponTurretDravon", Count = 1, Rounds = [] }, 101));
            index = plan.Upgrades.FindIndex(m => m.Kind == "company");
            Assert.That(control.ChangeUpgrade(grid, site, yard, plan, index, true), Is.EqualTo("strategic-upgrade-in-use"));
            company.Guns.Clear();
            var personal = drydock.GetRack(dock.PersonalGuns["pilot"] = new())!;
            personal.Ammo.AddRange(Enumerable.Repeat(new LoadItem { Proto = "30mmCartridge", Count = 1, Rounds = [] }, 21));
            index = plan.Upgrades.FindIndex(m => m.Kind == "equipment");
            Assert.That(control.ChangeUpgrade(grid, site, yard, plan, index, true), Is.EqualTo("strategic-upgrade-in-use"));
            personal.Ammo.Clear();
            for (var i = 0; i < plan.Upgrades.Count; i++)
                Assert.That(control.ChangeUpgrade(grid, site, yard, plan, i, true), Is.Null);
            Assert.That(site.Balance, Is.EqualTo(total));
            Assert.That(site.StationUpgrades, Is.Empty);
            Assert.That(plan.Used, Is.Zero);
            Assert.That(dock.MaxPersonalHulls, Is.EqualTo(2));
            maps.DeleteMap(server.Transform(grid).MapID);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SavesPoiWithActiveEquipment()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();

        await server.WaitAssertion(() =>
        {
            var station = StartPoi(pair, map);
            entities.GetComponent<StrategicOutpostComponent>(map.Grid).Balance = 1234;

            var centrifuge = Place(pair, map, "CentrifugeLatheMini", 0);
            var machine = entities.GetComponent<MachineComponent>(centrifuge);
            var board = machine.BoardContainer.ContainedEntities.Single();
            entities.GetComponent<MachineBoardComponent>(board).Flatpackable = true;
            var partCount = machine.PartContainer.Count;
            Assert.That(partCount, Is.Positive);
            var lathe = entities.GetComponent<LatheComponent>(centrifuge);
            lathe.Loop = true;
            ProtoId<LatheRecipePrototype> recipe = "UraniumCentrifugeProcessingMini";
            var lathes = server.System<LatheSystem>();
            Assert.That(lathes.TryAddToQueue(centrifuge, server.ProtoMan.Index(recipe), 2, canDebt: true), Is.True);

            var fridge = Place(pair, map, "SmartFridge", 1);
            var inventory = entities.GetComponent<SmartFridgeComponent>(fridge);
            Assert.That(entities.TrySpawnInContainer("Beaker", fridge, inventory.Container, out _), Is.True);

            var records = Place(pair, map, "ComputerTabletopStationRecords", 2);
            var search = new SetStationRecordFilter(StationRecordFilterType.Name, "Test")
            {
                UiKey = GeneralStationRecordConsoleKey.Key,
            };
            entities.EventBus.RaiseLocalEvent(records, search);

            var user = entities.SpawnAttachedTo(null, map.GridCoords);
            var caller = Place(pair, map, "Holopad", 3);
            var receiver = Place(pair, map, "Holopad", 4);
            var phone = entities.GetComponent<TelephoneComponent>(receiver);
            server.System<TelephoneSystem>().CallTelephone((caller, entities.GetComponent<TelephoneComponent>(caller)),
                (receiver, phone), user, new TelephoneCallOptions { IgnoreRange = true, ForceConnect = true, MuteReceiver = true });

            var mirror = Place(pair, map, "Mirror", 5);
            entities.GetComponent<MagicMirrorComponent>(mirror).DoAfter = new DoAfterId(user, 1);
            var piano = Place(pair, map, "PianoInstrument", 6);
            entities.AddComponent<ActiveInstrumentComponent>(piano).Tracks = [new MidiTrack()];

            SavePoi(pair);
            Assert.That(lathe.Queue, Has.Count.EqualTo(1));
            Assert.That(inventory.ContainedEntries, Is.Not.Empty);
            Assert.That(entities.GetComponent<GeneralStationRecordConsoleComponent>(records).Filter, Is.Not.Null);
            Assert.That(phone.LastCallerId, Is.Not.Null);
            Assert.That(phone.CurrentState, Is.EqualTo(TelephoneState.InCall));

            var grid = ReloadPoi(pair, map, station);
            Assert.That(entities.GetComponent<StrategicOutpostComponent>(grid).Balance, Is.EqualTo(1234));

            EntityUid Restored(int x) => maps.GetAnchoredEntities(grid, new Vector2i(x, 0)).Single();

            var restoredMachine = entities.GetComponent<MachineComponent>(Restored(0));
            var restoredBoard = restoredMachine.BoardContainer.ContainedEntities.Single();
            Assert.That(entities.GetComponent<MachineBoardComponent>(restoredBoard).Flatpackable, Is.True);
            Assert.That(restoredMachine.PartContainer.Count, Is.EqualTo(partCount));
            var restoredLathe = entities.GetComponent<LatheComponent>(Restored(0));
            Assert.That(restoredLathe.Loop, Is.True);
            Assert.That(restoredLathe.Queue, Is.Empty);
            Assert.That(entities.GetComponent<SmartFridgeComponent>(Restored(1)).ContainedEntries, Is.Empty);
            Assert.That(entities.GetComponent<GeneralStationRecordConsoleComponent>(Restored(2)).Filter, Is.Null);
            Assert.That(entities.HasComponent<ActiveListenerComponent>(Restored(3)), Is.False);
            var restoredPhone = entities.GetComponent<TelephoneComponent>(Restored(4));
            Assert.That(restoredPhone.CurrentState, Is.EqualTo(TelephoneState.Idle));
            Assert.That(restoredPhone.Muted, Is.False);
            Assert.That(restoredPhone.LastCallerId, Is.Null);
            Assert.That(entities.GetComponent<MagicMirrorComponent>(Restored(5)).DoAfter, Is.Null);
            Assert.That(entities.HasComponent<ActiveInstrumentComponent>(Restored(6)), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
