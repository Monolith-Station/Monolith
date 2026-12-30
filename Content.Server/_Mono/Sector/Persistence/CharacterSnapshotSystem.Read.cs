using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using Content.Server.DeviceNetwork.Systems;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Store.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Components;
using Robust.Shared.Map.Events;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class CharacterSnapshotSystem
{
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedGunSystem _guns = default!;
    [Dependency] private SharedWieldableSystem _wield = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private DeviceNetworkSystem _devices = default!;

    private sealed record Member(string Prototype, int Parent, int Owner, string? Container, string? StoreOwner);

    internal bool TryStage(string payload, [NotNullWhen(true)] out StagedCharacter? staged)
    {
        staged = null;
        if (payload.Length is 0 or > MaxCharacters)
            return false;
        LoadResult? result = null;
        try
        {
            using var reader = new StringReader(payload);
            if (DataNodeParser.ParseYamlStream(reader).Single().Root is not MappingDataNode snapshot)
                return false;
            if (!snapshot.Has("characterFormat"))
                snapshot = UpgradeLegacy(snapshot);
            if (snapshot.Get<ValueDataNode>("characterFormat").Value != Format)
                return false;

            var rootId = Number(snapshot, "root");
            var job = snapshot.Get<ValueDataNode>("job").Value;
            var members = new Dictionary<int, Member>();
            var nodes = snapshot.Get<SequenceDataNode>("members");
            var document = BuildDocument(nodes, rootId, members);
            if (!_loader.TryLoadGeneric(document, "stored character", out result, new MapLoadOptions
                {
                    ExpectedCategory = FileCategory.Entity,
                    DeserializationOptions = new DeserializationOptions { StoreYamlUids = true },
                }) || result.Orphans.Count != 1 || result.Maps.Count != 0 || result.Grids.Count != 0 ||
                result.Entities.Count != members.Count)
                throw new InvalidDataException($"Expected {members.Count} members, loaded {result?.Entities.Count}.");

            var body = result.Orphans.Single();
            if (Transform(body).ParentUid.IsValid() || LocalId(body) != rootId || !TryCollect(body, out var graph, out _) ||
                !result.NullspaceEntities.SetEquals(graph.DetachedOwners.Keys))
                throw new InvalidDataException("Invalid character root or detached members.");

            var stores = new List<StoreComponent>();
            var restored = new Dictionary<int, EntityUid>();
            foreach (var uid in graph.Ids.Keys)
            {
                if (!TryComp<YamlUidComponent>(uid, out var local))
                    continue;
                var parent = LocalId(Transform(uid).ParentUid);
                var owner = graph.DetachedOwners.TryGetValue(uid, out var detached) ? LocalId(detached) : 0;
                var container = _containers.TryGetContainingContainer(uid, out var slot) ? slot.ID : null;
                if (!members.Remove(local.Uid, out var expected) || expected.Parent != parent || expected.Owner != owner ||
                    expected.Container != container || (MetaData(uid).EntityPrototype?.ID ?? string.Empty) != expected.Prototype)
                    throw new InvalidDataException($"Changed character member {local.Uid} ({expected?.Prototype}).");
                restored.Add(local.Uid, uid);
                if (expected.StoreOwner != null)
                {
                    if (!TryComp<StoreComponent>(uid, out var store))
                        throw new InvalidDataException($"Missing store on {expected.Prototype}.");
                    store.AccountOwner = EntityUid.Invalid;
                    if (expected.StoreOwner == "sleeper")
                        stores.Add(store);
                }
            }
            if (members.Count != 0)
                throw new InvalidDataException($"Missing {members.Count} members including {members.First().Value.Prototype}.");
            RestoreSlots(nodes, restored);
            RestoreHands(body, snapshot);
            foreach (var uid in result.Entities)
            {
                if (TryComp<GunComponent>(uid, out var gun))
                {
                    if (TryComp<GunWieldBonusComponent>(uid, out var bonus))
                        _wield.RefreshModifiers((uid, bonus));
                    _guns.RefreshModifiers((uid, gun), gun.Holder);
                }
                RemComp<YamlUidComponent>(uid);
            }
            staged = new StagedCharacter(body, job, stores, new HashSet<EntityUid>(graph.Ids.Keys), result);
            return true;
        }
        catch (Exception e)
        {
            Log.Warning($"Couldn't stage character: {e}");
            return false;
        }
        finally
        {
            if (staged == null && result != null)
                _loader.Delete(result);
        }
    }

    private int LocalId(EntityUid uid) => uid.IsValid() ? CompOrNull<YamlUidComponent>(uid)?.Uid ?? -1 : 0;

    private static int Number(MappingDataNode node, string key) =>
        int.Parse(node.Get<ValueDataNode>(key).Value, CultureInfo.InvariantCulture);

    private MappingDataNode BuildDocument(SequenceDataNode nodes, int root, Dictionary<int, Member> members)
    {
        if (nodes.Count is 0 or > MaxMembers || root <= 0)
            throw new InvalidDataException("Invalid character size or root.");
        var groups = new Dictionary<string, SequenceDataNode>();
        var entities = new SequenceDataNode();
        var detached = new SequenceDataNode();
        var rules = Rules;
        BeforeEntityReadEvent? migrations = null;
        foreach (MappingDataNode node in nodes)
        {
            var id = Number(node, "uid");
            var proto = node.Get<ValueDataNode>("proto").Value;
            if (proto.Length != 0 && !_prototypes.HasIndex<EntityPrototype>(proto))
            {
                if (migrations == null)
                {
                    migrations = new BeforeEntityReadEvent();
                    RaiseLocalEvent(migrations);
                }
                if (!migrations.RenamedPrototypes.TryGetValue(proto, out var replacement) ||
                    !_prototypes.HasIndex<EntityPrototype>(replacement))
                    throw new InvalidDataException($"Missing character prototype {proto}.");
                proto = replacement;
            }
            var parent = node.Has("parent") ? Number(node, "parent") : 0;
            var owner = node.Has("owner") ? Number(node, "owner") : 0;
            node.TryGet<ValueDataNode>("container", out var container);
            node.TryGet<ValueDataNode>("storeOwner", out var store);
            if (id <= 0 || parent < 0 || owner < 0 || parent != 0 && owner != 0 ||
                (id == root) != (parent == 0 && owner == 0) || parent == 0 && container != null ||
                store?.Value is not (null or "sleeper" or "unavailable") ||
                !members.TryAdd(id, new Member(proto, parent, owner, container?.Value, store?.Value)))
                throw new InvalidDataException($"Invalid member {id} ({proto}).");
            if (owner != 0)
                detached.Add(Id(id));
            if (!groups.TryGetValue(proto, out var group))
            {
                groups[proto] = group = new SequenceDataNode();
                entities.Add(new MappingDataNode { { "proto", proto }, { "entities", group } });
            }
            var entity = new MappingDataNode { { "uid", Id(id) } };
            if (node.TryGet<ValueDataNode>("mapInit", out var init))
                entity.Add("mapInit", init);
            if (node.TryGet<SequenceDataNode>("missingComponents", out var missing))
                entity.Add("missingComponents", missing);
            RestoreComponents(node, entity, rules, parent);
            group.Add(entity);
        }
        foreach (var id in members.Keys)
        {
            var current = id;
            for (var depth = 0; current != root; depth++)
            {
                if (depth >= MaxDepth || !members.TryGetValue(current, out var member))
                    throw new InvalidDataException($"Broken or cyclic ownership chain at member {id}.");
                current = member.Parent != 0 ? member.Parent : member.Owner;
            }
        }
        if (!members.ContainsKey(root))
            throw new InvalidDataException("Missing character root.");
        return new MappingDataNode
        {
            { "meta", new MappingDataNode { { "format", Id(EntitySerializer.MapFormatVersion) }, { "category", "Entity" } } },
            { "maps", new SequenceDataNode() },
            { "grids", new SequenceDataNode() },
            { "tilemap", new MappingDataNode() },
            { "orphans", new SequenceDataNode { Id(root) } },
            { "nullspace", detached },
            { "entities", entities },
        };
    }

    private void RestoreComponents(MappingDataNode node, MappingDataNode entity, CharacterPersistenceRulesPrototype rules, int parent)
    {
        var components = new SequenceDataNode();
        MappingDataNode? transform = null;
        if (node.TryGet<SequenceDataNode>("components", out var saved))
        {
            foreach (MappingDataNode component in saved)
            {
                var type = component.Get<ValueDataNode>("type").Value;
                if (rules.Transient.Contains(type))
                    continue;
                if (!Factory.TryGetRegistration(type, out var registration))
                    throw new InvalidDataException($"Unknown saved component {type}.");
                if (registration.Unsaved)
                    continue;
                if (rules.Reinitialize.Contains(type))
                {
                    components.Add(new MappingDataNode { { "type", type } });
                    continue;
                }
                ResetFields(component, rules, type);
                ShiftTimes(component, rules, type, node.Has("custodyParent") ? null : _timing.CurTime);
                if (type == "Transform")
                    transform = component;
                components.Add(component);
            }
        }
        if (parent != 0)
        {
            if (transform == null)
                components.Add(transform = new MappingDataNode { { "type", "Transform" } });
            transform["parent"] = Id(parent);
        }
        entity.Add("components", components);
    }

    private void RestoreSlots(SequenceDataNode nodes, Dictionary<int, EntityUid> restored)
    {
        foreach (MappingDataNode node in nodes)
        {
            if (!node.TryGet<SequenceDataNode>("bindings", out var bindings))
                continue;
            var uid = restored[Number(node, "uid")];
            foreach (MappingDataNode binding in bindings)
            {
                var owner = restored[Number(binding, "owner")];
                var id = binding.Get<ValueDataNode>("slot").Value;
                var type = Factory.GetRegistration(binding.Get<ValueDataNode>("type").Value).Type;
                var key = binding.Get<ValueDataNode>("field").Value;
                var field = RuntimeFields(type).Single(f => f.Key == key);
                if (!TryComp(uid, type, out var component) || FieldValue(component, field.Member) is not ItemSlot slot ||
                    !_containers.TryGetContainer(owner, id, out var container) || container is not ContainerSlot)
                    throw new InvalidDataException($"Missing {type.Name}.{key} binding for {id}.");
                if (!_slots.TryGetSlot(owner, id, out var existing))
                    _slots.AddItemSlot(owner, id, slot);
                else if (existing != slot || existing.ContainerSlot != container)
                    throw new InvalidDataException($"Conflicting slot {type.Name}.{key}.");
            }
        }
        foreach (MappingDataNode node in nodes)
        {
            if (!node.TryGet<MappingDataNode>("slots", out var slots))
                continue;
            var uid = restored[Number(node, "uid")];
            foreach (var (id, locked) in slots)
            {
                if (!_slots.TryGetSlot(uid, id, out var slot) || slot.ContainerSlot == null)
                    throw new InvalidDataException($"Missing equipment slot {id}.");
                var expected = bool.Parse(((ValueDataNode) locked).Value);
                if (slot.Locked != expected)
                    _slots.SetLock(uid, slot, expected);
            }
        }
    }

    internal void Activate(StagedCharacter staged)
    {
        foreach (var uid in staged.Members)
        {
            if (TryComp<DeviceNetworkComponent>(uid, out var device) && device.AutoConnect &&
                !_devices.IsDeviceConnected(uid, device) && !_devices.ConnectDevice(uid, device))
                throw new InvalidDataException($"Couldn't reconnect {ToPrettyString(uid)}.");
        }
        SetPaused(staged.Members, false);
    }

    private void RestoreHands(EntityUid body, MappingDataNode snapshot)
    {
        var hands = snapshot.Get<MappingDataNode>("hands");
        foreach (var (name, location) in hands)
        {
            if (location is not ValueDataNode side || !Enum.TryParse<HandLocation>(side.Value, out var position) ||
                !Enum.IsDefined(position) || !_containers.TryGetContainer(body, name, out var existing) || existing is not ContainerSlot)
                throw new InvalidDataException($"Invalid hand {name}.");
            _hands.AddHand(body, name, position);
            if (!_hands.TryGetHand(body, name, out var hand) || hand.Location != position)
                throw new InvalidDataException($"Couldn't restore hand {name}.");
            if (hand.HeldEntity is { } held && TryComp<GunComponent>(held, out var gun))
                gun.Holder = body;
        }
        if (snapshot.TryGet<ValueDataNode>("activeHand", out var active) && (!hands.Has(active.Value) ||
            _hands.GetActiveHand(body)?.Name != active.Value && !_hands.TrySetActiveHand(body, active.Value)))
            throw new InvalidDataException("Invalid active hand.");
    }

    private static MappingDataNode UpgradeLegacy(MappingDataNode data)
    {
        var members = new SequenceDataNode();
        var snapshot = new MappingDataNode
        {
            { "characterFormat", Format },
            { "job", data.Get<ValueDataNode>("custodyJob") },
            { "hands", data.Get<MappingDataNode>("custodyHands") },
            { "members", members },
        };
        if (data.TryGet<ValueDataNode>("custodyActiveHand", out var active))
            snapshot.Add("activeHand", active);
        foreach (MappingDataNode group in data.Get<SequenceDataNode>("entities"))
        foreach (MappingDataNode member in group.Get<SequenceDataNode>("entities"))
        {
            member.Add("proto", group.Get<ValueDataNode>("proto"));
            var parent = Number(member, "custodyParent");
            if (parent == -1)
                snapshot.Add("root", member.Get<ValueDataNode>("uid"));
            else
                member.Add("parent", Id(parent));
            if (member.TryGet<ValueDataNode>("custodyContainer", out var container))
                member.Add("container", container);
            if (member.TryGet<ValueDataNode>("custodyStoreOwner", out var store))
                member.Add("storeOwner", store);
            members.Add(member);
        }
        return snapshot;
    }
}
