using System.Globalization;
using System.IO;
using System.Linq;
using Content.Shared.Body.Components;
using Content.Shared.DoAfter;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.Store.Components;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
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
                return new ValueDataNode("invalid");

            return new ValueDataNode(
                $"{id.ToString(CultureInfo.InvariantCulture)}/{value.Position.X.ToString(CultureInfo.InvariantCulture)},{value.Position.Y.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    internal bool TryPackBody(EntityUid body, EntityUid mind, string job, out string payload)
    {
        payload = string.Empty;
        var tree = new HashSet<EntityUid>();
        if (!HasComp<BodyComponent>(body) || !HasComp<MobStateComponent>(body) || !CollectBody(body, body, 0, tree))
            return false;

        try
        {
            var serializer = new EntitySerializer(_dependencies, new SerializationOptions
            {
                Category = FileCategory.Entity,
                MissingEntityBehaviour = MissingEntityBehaviour.Ignore,
            });
            var provider = serializer.SerializerProvider;
            provider.RegisterSerializer(new SkipRuntimeData<DoAfterComponent>());
            provider.RegisterSerializer(new SkipRuntimeData<ActiveDoAfterComponent>());
            provider.RegisterSerializer(new BodyCoordinatesWriter(serializer));
            serializer.ReserveYamlIds(tree);
            WriteCharacter(serializer, body);
            foreach (var member in tree)
            {
                if (member != body)
                    serializer.SerializeEntity(member);
            }
            if (serializer.GetCategory() != FileCategory.Entity || serializer.ErroringEntities.Count != 0 ||
                !tree.SetEquals(serializer.EntityData.Values.Select(v => v.Uid)))
                return false;

            foreach (var (uid, node) in serializer.EntityData.Values)
            {
                var parent = uid == body ? -1 : serializer.YamlUidMap[Transform(uid).ParentUid];
                node.Add("custodyParent", new ValueDataNode(parent.ToString(CultureInfo.InvariantCulture)));
                if (uid != body && _bodyContainers.TryGetContainingContainer(uid, out var container))
                    node.Add("custodyContainer", new ValueDataNode(container.ID));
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
                return false;
            payload = output.ToString();
            return true;
        }
        catch (Exception e)
        {
            Log.Warning($"Couldn't pack a stored body: {e}");
            return false;
        }
    }

    private static void StripInvalidRefs(DataNode node)
    {
        switch (node)
        {
            case MappingDataNode mapping:
                if (mapping.TryGet<ValueDataNode>("type", out var type) && type.Value == "MindContainer")
                    mapping.Remove("mind");

                foreach (var key in mapping.Keys.ToList())
                {
                    var child = mapping[key];
                    if (child is ValueDataNode { Value: "invalid" })
                    {
                        mapping.Remove(key);
                        continue;
                    }

                    StripInvalidRefs(child);
                }
                break;

            case SequenceDataNode sequence:
                for (var i = sequence.Count - 1; i >= 0; i--)
                {
                    var child = sequence[i];
                    if (child is ValueDataNode { Value: "invalid" })
                    {
                        sequence.RemoveAt(i);
                        continue;
                    }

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
                    StripInvalidRefs(node);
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
                if (!TryComp<YamlUidComponent>(uid, out var yamlUid))
                    continue;
                if (storeOwners.TryGetValue(yamlUid.Uid, out var sleeperOwnsStore))
                {
                    if (!TryComp<StoreComponent>(uid, out var store))
                        return false;
                    store.AccountOwner = EntityUid.Invalid;
                    if (sleeperOwnsStore)
                        (ownedStores ??= []).Add(store);
                }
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
