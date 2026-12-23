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
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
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

    internal bool TryPackBody(EntityUid body, string job, out string payload)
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
                ClearRuntimeBodyLinks(node);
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

    private static void ClearRuntimeBodyLinks(MappingDataNode node)
    {
        if (!node.TryGet<SequenceDataNode>("components", out var components))
            return;

        for (var i = components.Count - 1; i >= 0; i--)
        {
            var component = (MappingDataNode) components[i];
            switch (component.Get<ValueDataNode>("type").Value)
            {
                case "MindContainer":
                    component.Remove("mind");
                    break;
                case "DoAfter":
                case "ActiveDoAfter":
                    components.RemoveAt(i);
                    break;
            }
        }
    }

    internal bool TryStageBody(string payload, out EntityUid body, out string job)
    {
        body = default;
        job = string.Empty;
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
                    ClearRuntimeBodyLinks(node);
                }
            }

            if (!_mapLoader.TryLoadGeneric(data, "stored body", out result, new MapLoadOptions
                {
                    ExpectedCategory = FileCategory.Entity,
                    DeserializationOptions = new DeserializationOptions { StoreYamlUids = true },
                }) || result.Orphans.Count != 1 || result.RootNodes.Count != 1 || result.Entities.Count != members.Count ||
                result.Maps.Count != 0 || result.Grids.Count != 0 || result.NullspaceEntities.Count != 0)
                return false;

            var root = result.Orphans.Single();
            var tree = new HashSet<EntityUid>();
            if (Transform(root).ParentUid.IsValid() || !HasComp<BodyComponent>(root) || !HasComp<MobStateComponent>(root) ||
                HasComp<ActorComponent>(root) || TryComp<MindContainerComponent>(root, out var mind) && mind.HasMind ||
                !CollectBody(root, root, 0, tree) || !tree.SetEquals(result.Entities))
                return false;

            foreach (var uid in tree)
            {
                var parent = uid == root ? -1 : Comp<YamlUidComponent>(Transform(uid).ParentUid).Uid;
                var container = _bodyContainers.TryGetContainingContainer(uid, out var con) ? con.ID : null;
                if (!members.Remove(Comp<YamlUidComponent>(uid).Uid, out var entry) ||
                    entry.Proto != (MetaData(uid).EntityPrototype?.ID ?? string.Empty) || entry.Parent != parent || entry.Container != container)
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
