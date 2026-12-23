using System.Globalization;
using System.IO;
using System.Linq;
using Content.Shared.Body.Components;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs.Components;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Serialization;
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
            EntityManager.IsQueuedForDeletion(uid) || MetaData(uid).EntityPrototype == null || HasComp<MindComponent>(uid) ||
            HasComp<MapGridComponent>(uid) || HasComp<MapComponent>(uid) ||
            uid != body && (HasComp<ActorComponent>(uid) || HasComp<BodyComponent>(uid) ||
                TryComp<MindContainerComponent>(uid, out var nested) && nested.HasMind))
            return false;

        var children = Transform(uid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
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

    internal bool TryPackBody(EntityUid body, out string payload)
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
            serializer.SerializeEntityRecursive(body);
            if (serializer.GetCategory() != FileCategory.Entity || serializer.ErroringEntities.Count != 0 ||
                !tree.SetEquals(serializer.EntityData.Values.Select(v => v.Uid)))
                return false;

            foreach (var (uid, node) in serializer.EntityData.Values)
            {
                var parent = uid == body ? -1 : serializer.YamlUidMap[Transform(uid).ParentUid];
                node.Add("custodyParent", new ValueDataNode(parent.ToString(CultureInfo.InvariantCulture)));
                if (uid != body && _bodyContainers.TryGetContainingContainer(uid, out var container))
                    node.Add("custodyContainer", new ValueDataNode(container.ID));
                if (!node.TryGet<SequenceDataNode>("components", out var components))
                    continue;
                foreach (MappingDataNode component in components)
                {
                    if (component.Get<ValueDataNode>("type").Value == "MindContainer")
                        component.Remove("mind");
                }
            }

            using var output = new StringWriter();
            new YamlStream(new YamlDocument(serializer.Write().ToYaml())).Save(new YamlMappingFix(new Emitter(output)), false);
            if (output.GetStringBuilder().Length > MaxBodyCharacters)
                return false;
            payload = output.ToString();
            return true;
        }
        catch (Exception e)
        {
            Log.Warning($"Couldn't pack a stored body: {e.GetType().Name}.");
            return false;
        }
    }

    internal bool TryStageBody(string payload, out EntityUid body)
    {
        body = default;
        if (payload.Length is 0 or > MaxBodyCharacters)
            return false;

        LoadResult? result = null;
        var accepted = false;
        try
        {
            using var reader = new StringReader(payload);
            if (DataNodeParser.ParseYamlStream(reader).Single().Root is not MappingDataNode data)
                return false;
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
                }
            }

            if (!_mapLoader.TryLoadGeneric(data, "stored body", out result, new MapLoadOptions
                {
                    ExpectedCategory = FileCategory.Entity,
                    DeserializationOptions = new DeserializationOptions { StoreYamlUids = true },
                }) || result.Orphans.Count != 1 || result.RootNodes.Count != 1 || result.Entities.Count != members.Count)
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
                    entry.Proto != MetaData(uid).EntityPrototype?.ID || entry.Parent != parent || entry.Container != container)
                    return false;
            }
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
