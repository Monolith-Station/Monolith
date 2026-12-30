using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.Body.Components;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.Storage;
using Content.Shared.Store.Components;
using Robust.Shared.Audio.Components;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class CharacterSnapshotSystem : EntitySystem
{
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private ToggleableClothingSystem _clothing = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private MetaDataSystem _metadata = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private ISerializationManager _serialization = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const int MaxMembers = 1024;
    private const int MaxDepth = 64;
    private const int MaxCharacters = 4 * 1024 * 1024;
    private const string Format = "3";

    private static ProtoId<CharacterPersistenceRulesPrototype> DefaultRules = "Default";
    private CharacterPersistenceRulesPrototype Rules => _prototypes.Index(DefaultRules);

    internal sealed record StagedCharacter(EntityUid Body, string Job, List<StoreComponent> OwnedStores,
        HashSet<EntityUid> Members, LoadResult Result);

    private sealed class Graph(EntityUid root)
    {
        public EntityUid Root = root;
        public Dictionary<EntityUid, int> Ids = new();
        public Dictionary<EntityUid, EntityUid> DetachedOwners = new();
        public List<(Type Type, MemberInfo Field)> OwnedEntities = new();
    }

    internal bool TryCapture(EntityUid body, EntityUid mind, string job, out string payload,
        out HashSet<EntityUid> members, out EntityUid failure)
    {
        payload = string.Empty;
        members = [];
        failure = body;
        try
        {
            if (!TryCollect(body, out var graph, out failure))
                return false;

            var saved = WriteSnapshot(graph, mind, job, ref failure);
            failure = body;
            if (!TryStage(saved, out var check))
                return false;
            Discard(check);
            members.UnionWith(graph.Ids.Keys);
            payload = saved;
            return true;
        }
        catch (Exception e)
        {
            Log.Warning($"Couldn't save character member {ToPrettyString(failure)}: {e}");
            return false;
        }
    }

    internal void Discard(StagedCharacter staged) => _loader.Delete(staged.Result);

    internal void SetPaused(HashSet<EntityUid> members, bool paused)
    {
        foreach (var uid in members)
        {
            if (TryComp(uid, out MetaDataComponent? meta) && !TerminatingOrDeleted(uid, meta) && meta.EntityPaused != paused)
                _metadata.SetEntityPaused(uid, paused, meta);
        }
    }

    private bool TryCollect(EntityUid body, [NotNullWhen(true)] out Graph? graph, out EntityUid failure)
    {
        graph = new Graph(body);
        failure = body;
        foreach (var (name, keys) in Rules.OwnedEntities)
        {
            var type = Factory.GetRegistration(name).Type;
            foreach (var key in keys)
                graph.OwnedEntities.Add((type, RuntimeFields(type).Single(field => field.Key == key).Member));
        }
        if (!HasComp<BodyComponent>(body) || !HasComp<MobStateComponent>(body) ||
            HasComp<ActorComponent>(body) || MetaData(body).EntityPrototype == null ||
            !Collect(graph, body, 0, ref failure))
        {
            Log.Warning($"Invalid character member {ToPrettyString(failure)} after {graph.Ids.Count} members.");
            return false;
        }

        foreach (var uid in graph.Ids.Keys)
        {
            if (HasRequiredLinks(graph, uid))
                continue;
            failure = uid;
            Log.Warning($"Unresolved equipment, container or joint on {ToPrettyString(uid)}.");
            return false;
        }
        return true;
    }

    private bool Collect(Graph graph, EntityUid uid, int depth, ref EntityUid failure)
    {
        failure = uid;
        if (depth > MaxDepth || graph.Ids.Count >= MaxMembers || !graph.Ids.TryAdd(uid, graph.Ids.Count + 1) ||
            TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) || HasComp<MindComponent>(uid) ||
            HasComp<MapGridComponent>(uid) || HasComp<MapComponent>(uid) || HasComp<ActorComponent>(uid) ||
            uid != graph.Root && HasComp<BodyComponent>(uid) || TryComp<MindContainerComponent>(uid, out var mind) && mind.HasMind)
            return false;

        var children = Transform(uid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (HasComp<AudioComponent>(child) && !_containers.IsEntityInContainer(child))
                continue;
            if (!Collect(graph, child, depth + 1, ref failure))
                return false;
        }

        foreach (var (type, field) in graph.OwnedEntities)
        {
            if (!TryComp(uid, type, out var component) || FieldValue(component, field) is not EntityUid owned)
                continue;
            failure = uid;
            if (!TryComp(owned, out TransformComponent? transform) || transform.ParentUid.IsValid() ||
                !graph.DetachedOwners.TryAdd(owned, uid) || !Collect(graph, owned, depth + 1, ref failure))
                return false;
        }
        return true;
    }

    private bool HasRequiredLinks(Graph graph, EntityUid uid)
    {
        if (TryComp<ContainerManagerComponent>(uid, out var manager))
        {
            foreach (var container in _containers.GetAllContainers(uid, manager))
            foreach (var item in container.ContainedEntities)
            {
                if (!graph.Ids.ContainsKey(item) || Transform(item).ParentUid != uid ||
                    !_containers.TryGetContainingContainer(item, out var actual) || actual != container)
                    return false;
            }
        }
        if (TryComp<VirtualItemComponent>(uid, out var blocker) && !graph.Ids.ContainsKey(blocker.BlockingEntity))
            return false;
        if (TryComp<JointComponent>(uid, out var joints) && joints.JointCount != 0)
        {
            foreach (var joint in joints.GetJoints.Values)
            {
                if (!graph.Ids.ContainsKey(joint.BodyAUid) || !graph.Ids.ContainsKey(joint.BodyBUid))
                    return false;
            }
        }
        if (TryComp<ToggleableClothingComponent>(uid, out var suit) &&
            _clothing.GetAttachedClothingsList(uid, suit) is { } pieces)
        {
            foreach (var piece in pieces)
            {
                if (!graph.Ids.ContainsKey(piece))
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
}
