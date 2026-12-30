using System.Globalization;
using System.IO;
using System.Linq;
using Content.Shared.Body.Components;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.Storage;
using Content.Shared.Store.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Player;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Serialization.TypeSerializers.Interfaces;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorPoiPersistenceSystem
{
    [Dependency] private SharedContainerSystem _bodyContainers = default!;

    private const string InvalidBodyLink = "!invalidBodyLink";
    private const int MaxBodyEntities = 1024;
    private const int MaxBodyDepth = 64;
    private const int MaxBodyCharacters = 4 * 1024 * 1024;

    private bool CollectBody(EntityUid body, EntityUid uid, int depth, HashSet<EntityUid> tree)
    {
        if (depth > MaxBodyDepth || tree.Count >= MaxBodyEntities || !tree.Add(uid) || TerminatingOrDeleted(uid) ||
            EntityManager.IsQueuedForDeletion(uid) || uid == body && MetaData(uid).EntityPrototype == null || HasComp<MindComponent>(uid) ||
            HasComp<MapGridComponent>(uid) || HasComp<MapComponent>(uid) ||
            uid != body && (HasComp<ActorComponent>(uid) || HasComp<BodyComponent>(uid) ||
                TryComp<MindContainerComponent>(uid, out var nested) && nested.HasMind))
            return false;

        var children = Transform(uid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (HasComp<Robust.Shared.Audio.Components.AudioComponent>(child) && !_bodyContainers.IsEntityInContainer(child))
                continue;
            if (!CollectBody(body, child, depth + 1, tree))
                return false;
        }

        if (TryComp<ContainerManagerComponent>(uid, out var manager))
        {
            foreach (var container in _bodyContainers.GetAllContainers(uid, manager))
            foreach (var item in container.ContainedEntities)
            {
                if (!tree.Contains(item) || Transform(item).ParentUid != uid ||
                    !_bodyContainers.TryGetContainingContainer(item, out var actual) || actual != container)
                    return false;
            }
        }
        return true;
    }

    [Dependency] private IComponentFactory _bodyFactory = default!;
    [Dependency] private SharedHandsSystem _bodyHands = default!;
    [Dependency] private ToggleableClothingSystem _bodyClothing = default!;
    [Dependency] private SharedGunSystem _bodyGuns = default!;

    private bool HasBodyLinks(EntityUid uid, HashSet<EntityUid> tree)
    {
        if (TryComp<VirtualItemComponent>(uid, out var blocker) && !tree.Contains(blocker.BlockingEntity))
            return false;
        if (TryComp<JointComponent>(uid, out var joints) && joints.JointCount != 0)
        {
            foreach (var joint in joints.GetJoints.Values)
            {
                if (!tree.Contains(joint.BodyAUid) || !tree.Contains(joint.BodyBUid))
                    return false;
            }
        }
        if (TryComp<ToggleableClothingComponent>(uid, out var suit) &&
            _bodyClothing.GetAttachedClothingsList(uid, suit) is { } pieces)
        {
            foreach (var piece in pieces)
            {
                if (!tree.Contains(piece))
                    return false;
            }
        }
        if (TryComp<StorageComponent>(uid, out var storage))
        {
            foreach (var item in storage.Container.ContainedEntities)
            {
                if (!storage.StoredItems.ContainsKey(item))
                    return false;
            }
        }
        return true;
    }

    private void WriteCharacter(EntitySerializer serializer, EntityUid body)
    {
        var prototype = MetaData(body).EntityPrototype!;
        var id = serializer.YamlUidMap[body];
        var components = new SequenceDataNode();
        var missing = new SequenceDataNode();
        foreach (var component in AllComps(body))
        {
            var type = component.GetType();
            var registration = _bodyFactory.GetRegistration(type);
            if (registration.Unsaved || component.Deleted || component is DoAfterComponent or ActiveDoAfterComponent)
                continue;
            var data = _serialization.WriteValueAs<MappingDataNode>(type, component,
                alwaysWrite: prototype.Components.ContainsKey(registration.Name), context: serializer);
            data.InsertAt(0, "type", new ValueDataNode(registration.Name));
            components.Add(data);
        }
        foreach (var (name, entry) in prototype.Components)
        {
            if (!TryComp(body, entry.Component.GetType(), out var component) ||
                component.Deleted)
                missing.Add(new ValueDataNode(name));
        }
        serializer.Orphans.Add(id);
        serializer.Prototypes.Add(prototype.ID, [id]);
        serializer.EntityData.Add(id, (body, new MappingDataNode
        {
            { "uid", id.ToString(CultureInfo.InvariantCulture) },
            { "mapInit", "true" },
            { "components", components },
            { "missingComponents", missing },
        }));
    }

    private sealed class BodyCoordinatesWriter(EntitySerializer serializer) : ITypeWriter<EntityCoordinates>
    {
        public DataNode Write(ISerializationManager serializationManager, EntityCoordinates value,
            IDependencyCollection dependencies, bool alwaysWrite = false, ISerializationContext? context = null)
        {
            if (!value.EntityId.IsValid() || !serializer.YamlUidMap.TryGetValue(value.EntityId, out var id))
                return serializer.InvalidNode;

            return new ValueDataNode(
                $"{id.ToString(CultureInfo.InvariantCulture)}/{value.Position.X.ToString(CultureInfo.InvariantCulture)},{value.Position.Y.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    internal bool TryPackBody(EntityUid body, EntityUid mind, string job, out string payload)
    {
        payload = string.Empty;
        var tree = new HashSet<EntityUid>();
        if (!HasComp<BodyComponent>(body) || !HasComp<MobStateComponent>(body) || !CollectBody(body, body, 0, tree))
        {
            Log.Warning($"Couldn't collect a stored body after {tree.Count} entities.");
            return false;
        }

        try
        {
            var serializer = new EntitySerializer(_dependencies, new SerializationOptions
            {
                Category = FileCategory.Entity,
                MissingEntityBehaviour = MissingEntityBehaviour.Ignore,
            });
            serializer.InvalidNode.Tag = InvalidBodyLink;
            var provider = serializer.SerializerProvider;
            provider.RegisterSerializer(new SkipRuntimeData<DoAfterComponent>());
            provider.RegisterSerializer(new SkipRuntimeData<ActiveDoAfterComponent>());
            provider.RegisterSerializer(new SkipRuntimeData<UserInterfaceUserComponent>());
            provider.RegisterSerializer(new GridLinks<ItemStorageLocation>());
            provider.RegisterSerializer(new BodyCoordinatesWriter(serializer));
            serializer.ReserveYamlIds(tree);
            WriteCharacter(serializer, body);
            foreach (var member in tree)
            {
                if (!HasBodyLinks(member, tree))
                {
                    Log.Warning($"Unresolved equipment or joint on {MetaData(member).EntityPrototype?.ID} during storage.");
                    return false;
                }
                if (member != body)
                    serializer.SerializeEntity(member);
            }
            if (serializer.GetCategory() != FileCategory.Entity || serializer.ErroringEntities.Count != 0 ||
                !tree.SetEquals(serializer.EntityData.Values.Select(v => v.Uid)))
            {
                Log.Warning($"Incomplete body snapshot: {serializer.EntityData.Count}/{tree.Count} members, {serializer.ErroringEntities.Count} errors.");
                return false;
            }

            foreach (var (uid, node) in serializer.EntityData.Values)
            {
                var parent = uid == body ? -1 : serializer.YamlUidMap[Transform(uid).ParentUid];
                node.Add("custodyParent", new ValueDataNode(parent.ToString(CultureInfo.InvariantCulture)));
                if (uid != body && _bodyContainers.TryGetContainingContainer(uid, out var container))
                    node.Add("custodyContainer", new ValueDataNode(container.ID));
                if (TryComp<DamageableComponent>(uid, out var damage) && damage.TotalDamage > 0)
                    GetOrAddComponent(node, "Damageable")["damage"] = _serialization.WriteValue(damage.Damage, context: serializer, notNullableOverride: true);
                CleanBodyEntity(node);
                StripInvalidRefs(node);
                if (TryComp<StoreComponent>(uid, out var store) && store.AccountOwner is { Valid: true } owner && !tree.Contains(owner))
                    node.Add("custodyStoreOwner", new ValueDataNode(owner == mind ? "sleeper" : "unavailable"));
            }

            using var output = new StringWriter();
            var data = serializer.Write();
            data.Add("custodyJob", new ValueDataNode(job));
            var hands = new MappingDataNode();
            if (HasComp<HandsComponent>(body))
            {
                foreach (var hand in _bodyHands.EnumerateHands(body))
                    hands.Add(hand.Name, new ValueDataNode(hand.Location.ToString()));
                if (_bodyHands.GetActiveHand(body) is { } active)
                    data.Add("custodyActiveHand", new ValueDataNode(active.Name));
            }
            data.Add("custodyHands", hands);
            new YamlStream(new YamlDocument(data.ToYaml())).Save(new YamlMappingFix(new Emitter(output)), false);
            if (output.GetStringBuilder().Length > MaxBodyCharacters)
            {
                Log.Warning($"Stored body exceeds the snapshot limit ({output.GetStringBuilder().Length} characters).");
                return false;
            }
            payload = output.ToString();
            return true;
        }
        catch (Exception e)
        {
            Log.Warning($"Couldn't pack a stored body: {e}");
            return false;
        }
    }

    private static void CleanBodyEntity(MappingDataNode node)
    {
        if (node.Has("mapInit"))
            node.Remove("paused");
        if (node.TryGet<SequenceDataNode>("components", out var components))
        {
            foreach (MappingDataNode component in components)
            {
                switch (component.Get<ValueDataNode>("type").Value)
                {
                    case "PlayerJob":
                        component.Remove("spawnStation");
                        component.Remove("spawnCoordinates");
                        break;
                    case "MindContainer":
                        component.Remove("mind");
                        break;
                }
            }
        }
    }

    private static void StripInvalidRefs(DataNode node)
    {
        switch (node)
        {
            case MappingDataNode mapping:
                List<string>? removed = null;
                foreach (var (key, child) in mapping)
                {
                    if (child.Tag == InvalidBodyLink)
                        (removed ??= []).Add(key);
                    else
                        StripInvalidRefs(child);
                }
                if (removed != null)
                {
                    foreach (var key in removed)
                        mapping.Remove(key);
                }
                break;

            case SequenceDataNode sequence:
                for (var i = sequence.Count - 1; i >= 0; i--)
                {
                    var child = sequence[i];
                    if (child.Tag == InvalidBodyLink)
                        sequence.RemoveAt(i);
                    else
                        StripInvalidRefs(child);
                }
                break;
        }
    }

    internal bool TryStageBody(string payload, out EntityUid body, out string job, out List<StoreComponent>? ownedStores)
    {
        body = default;
        job = string.Empty;
        ownedStores = null;
        if (payload.Length is 0 or > MaxBodyCharacters)
            return false;

        LoadResult? result = null;
        var accepted = false;
        try
        {
            using var reader = new StringReader(payload);
            if (DataNodeParser.ParseYamlStream(reader).Single().Root is not MappingDataNode data)
                return false;
            job = data.Get<ValueDataNode>("custodyJob").Value;
            data.Remove("custodyJob");
            var hands = data.Get<MappingDataNode>("custodyHands");
            data.Remove("custodyHands");
            data.TryGet<ValueDataNode>("custodyActiveHand", out var active);
            data.Remove("custodyActiveHand");
            var members = new Dictionary<int, (string Proto, int Parent, string? Container)>();
            var storeOwners = new Dictionary<int, bool>();
            foreach (MappingDataNode group in data.Get<SequenceDataNode>("entities"))
            {
                var proto = group.Get<ValueDataNode>("proto").Value;
                foreach (MappingDataNode node in group.Get<SequenceDataNode>("entities"))
                {
                    var id = int.Parse(node.Get<ValueDataNode>("uid").Value, CultureInfo.InvariantCulture);
                    var parent = int.Parse(node.Get<ValueDataNode>("custodyParent").Value, CultureInfo.InvariantCulture);
                    node.TryGet<ValueDataNode>("custodyContainer", out var container);
                    if (members.Count >= MaxBodyEntities || !members.TryAdd(id, (proto, parent, container?.Value)))
                        return false;
                    node.Remove("custodyParent");
                    node.Remove("custodyContainer");
                    CleanBodyEntity(node);
                    if (node.TryGet<ValueDataNode>("custodyStoreOwner", out var storeOwner))
                    {
                        storeOwners.Add(id, storeOwner.Value == "sleeper");
                        node.Remove("custodyStoreOwner");
                    }
                }
            }

            if (!_mapLoader.TryLoadGeneric(data, "stored body", out result, new MapLoadOptions
                {
                    ExpectedCategory = FileCategory.Entity,
                    DeserializationOptions = new DeserializationOptions { StoreYamlUids = true },
                }) || result.Orphans.Count != 1 || result.RootNodes.Count != 1 ||
                result.Maps.Count != 0 || result.Grids.Count != 0 || result.NullspaceEntities.Count != 0)
            {
                Log.Warning($"TryStageBody load mismatch: orphans={result?.Orphans.Count}, roots={result?.RootNodes.Count}, entities={result?.Entities.Count}/{members.Count}, maps={result?.Maps.Count}, grids={result?.Grids.Count}, nullspace={result?.NullspaceEntities.Count}.");
                return false;
            }

            var root = result.Orphans.Single();
            var tree = new HashSet<EntityUid>();
            if (Transform(root).ParentUid.IsValid() || !HasComp<BodyComponent>(root) || !HasComp<MobStateComponent>(root) ||
                HasComp<ActorComponent>(root) || TryComp<MindContainerComponent>(root, out var mind) && mind.HasMind ||
                !CollectBody(root, root, 0, tree))
            {
                Log.Warning($"TryStageBody tree validation failed: tree={tree.Count}, entities={result.Entities.Count}.");
                return false;
            }

            foreach (var uid in tree)
            {
                if (!HasBodyLinks(uid, tree))
                {
                    Log.Warning($"Unresolved equipment or joint on {MetaData(uid).EntityPrototype?.ID} during wake.");
                    return false;
                }
                if (!TryComp<YamlUidComponent>(uid, out var yamlUid))
                    continue;
                var parent = uid == root ? -1 : CompOrNull<YamlUidComponent>(Transform(uid).ParentUid)?.Uid;
                var container = _bodyContainers.TryGetContainingContainer(uid, out var slot) ? slot.ID : null;
                if (!members.Remove(yamlUid.Uid, out var expected) || expected.Parent != parent ||
                    expected.Container != container || (MetaData(uid).EntityPrototype?.ID ?? string.Empty) != expected.Proto)
                {
                    Log.Warning($"Stored body member {yamlUid.Uid} ({expected.Proto}) changed prototype, parent or container.");
                    return false;
                }
                if (storeOwners.TryGetValue(yamlUid.Uid, out var sleeperOwnsStore))
                {
                    if (!TryComp<StoreComponent>(uid, out var store))
                        return false;
                    store.AccountOwner = EntityUid.Invalid;
                    if (sleeperOwnsStore)
                        (ownedStores ??= []).Add(store);
                }
            }
            if (members.Count != 0)
            {
                Log.Warning($"Stored body lost {members.Count} members during loading, including {members.First().Value.Proto}.");
                return false;
            }
            if (active != null && !hands.Children.Any(pair => pair.Key == active.Value))
                return false;
            foreach (var (name, location) in hands.Children)
            {
                if (location is not ValueDataNode side ||
                    !Enum.TryParse<HandLocation>(side.Value, out var position) || !Enum.IsDefined(position) ||
                    !_bodyContainers.TryGetContainer(root, name, out var existing) || existing is not ContainerSlot)
                    return false;
                _bodyHands.AddHand(root, name, position);
                if (!_bodyHands.TryGetHand(root, name, out var hand) || hand.Location != position)
                    return false;
                if (hand.HeldEntity is { } held && TryComp<GunComponent>(held, out var gun))
                {
                    gun.Holder = root;
                    _bodyGuns.RefreshModifiers((held, gun), root);
                }
            }
            if (active != null && _bodyHands.GetActiveHand(root)?.Name != active.Value &&
                !_bodyHands.TrySetActiveHand(root, active.Value))
                return false;
            foreach (var uid in tree)
                RemComp<YamlUidComponent>(uid);
            body = root;
            accepted = true;
            return true;
        }
        catch (Exception e)
        {
            Log.Warning($"Couldn't stage a stored body: {e.GetType().Name}.");
            return false;
        }
        finally
        {
            if (!accepted && result != null)
                _mapLoader.Delete(result);
        }
    }
}
