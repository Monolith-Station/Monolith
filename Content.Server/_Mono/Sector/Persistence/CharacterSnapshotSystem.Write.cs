using System.Globalization;
using System.IO;
using System.Reflection;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.Hands.Components;
using Content.Shared.StatusEffect;
using Content.Shared.Storage;
using Content.Shared.Store;
using Content.Shared.Store.Components;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Map;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;
using Robust.Shared.Serialization.TypeSerializers.Interfaces;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class CharacterSnapshotSystem
{
    [Dependency] private IDependencyCollection _dependencies = default!;

    private const string External = "!externalCharacterLink";
    private Dictionary<Type, List<(string Key, MemberInfo Member)>> _runtimeFields = new();
    private System.Runtime.CompilerServices.ConditionalWeakTable<IComponent, MappingDataNode> _baselines = new();

    private static ValueDataNode Id(int id) => new(id.ToString(CultureInfo.InvariantCulture));

    private string WriteSnapshot(Graph graph, EntityUid mind, string job, ref EntityUid failure)
    {
        var context = new EntitySerializer(_dependencies, new SerializationOptions
        {
            MissingEntityBehaviour = MissingEntityBehaviour.Ignore,
        });
        context.InvalidNode.Tag = External;
        context.SerializerProvider.RegisterSerializer(new SectorPoiPersistenceSystem.GridLinks<ItemStorageLocation>());
        context.SerializerProvider.RegisterSerializer(new CoordinatesWriter(context));
        context.SerializerProvider.RegisterSerializer(new CatalogWriter());
        foreach (var (uid, id) in graph.Ids)
            context.YamlUidMap.Add(uid, id);

        var hands = new MappingDataNode();
        var members = new SequenceDataNode();
        var data = new MappingDataNode
        {
            { "characterFormat", Format },
            { "job", job },
            { "root", Id(graph.Ids[graph.Root]) },
            { "hands", hands },
            { "members", members },
        };
        if (HasComp<HandsComponent>(graph.Root))
        {
            foreach (var hand in _hands.EnumerateHands(graph.Root))
                hands.Add(hand.Name, new ValueDataNode(hand.Location.ToString()));
            if (_hands.GetActiveHand(graph.Root) is { } active)
                data.Add("activeHand", new ValueDataNode(active.Name));
        }

        var rules = Rules;
        foreach (var (uid, id) in graph.Ids)
        {
            failure = uid;
            var meta = MetaData(uid);
            var node = new MappingDataNode
            {
                { "uid", Id(id) },
                { "proto", meta.EntityPrototype?.ID ?? string.Empty },
            };
            if (uid == graph.Root || meta.EntityLifeStage == EntityLifeStage.MapInitialized)
                node.Add("mapInit", new ValueDataNode("true"));
            if (graph.DetachedOwners.TryGetValue(uid, out var owner))
                node.Add("owner", Id(graph.Ids[owner]));
            else if (uid != graph.Root)
            {
                node.Add("parent", Id(graph.Ids[Transform(uid).ParentUid]));
                if (_containers.TryGetContainingContainer(uid, out var slot))
                    node.Add("container", new ValueDataNode(slot.ID));
            }
            if (TryComp<StoreComponent>(uid, out var store))
            {
                if (store.FullListingsCatalog.Count != 0)
                    node.Add("catalog", new ValueDataNode("true"));
                if (store.AccountOwner is { } account && !graph.Ids.ContainsKey(account))
                    node.Add("storeOwner", new ValueDataNode(account.IsValid() && account == mind ? "sleeper" : "unavailable"));
            }
            WriteComponents(context, rules, uid, meta, node);
            members.Add(node);
        }

        failure = graph.Root;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        new YamlStream(new YamlDocument(data.ToYaml())).Save(new YamlMappingFix(new Emitter(output)), false);
        if (output.GetStringBuilder().Length > MaxCharacters)
            throw new InvalidDataException($"Character exceeds {MaxCharacters} characters.");
        return output.ToString();
    }

    private void WriteComponents(EntitySerializer context, CharacterPersistenceRulesPrototype rules,
        EntityUid uid, MetaDataComponent meta, MappingDataNode node)
    {
        var prototype = meta.EntityPrototype;
        var components = new SequenceDataNode();
        var now = _timing.CurTime - _metadata.GetPauseTime(uid, meta);
        foreach (var component in AllComps(uid))
        {
            var reg = Factory.GetRegistration(component);
            if (reg.Unsaved || component.LifeStage >= ComponentLifeStage.Stopping || rules.Transient.Contains(reg.Name))
                continue;
            try
            {
                var type = component.GetType();
                var defaults = prototype?.Components.TryGetValue(reg.Name, out var entry) == true ? entry.Component : null;
                MappingDataNode data;
                if (rules.Reinitialize.Contains(reg.Name))
                {
                    if (defaults != null)
                        continue;
                    data = new MappingDataNode();
                }
                else
                {
                    data = _serialization.WriteValueAs<MappingDataNode>(type, component, defaults != null, context);
                    if (defaults != null)
                    {
                        if (!_baselines.TryGetValue(defaults, out var baseline))
                        {
                            baseline = _serialization.WriteValueAs<MappingDataNode>(type, defaults, true, context);
                            _baselines.Add(defaults, baseline);
                        }
                        foreach (var (key, value) in baseline)
                        {
                            if (data.TryGet(key, out var current) && current.Equals(value))
                                data.Remove(key);
                        }
                    }
                    WriteRuntimeFields(context, node, data, component, reg.Name, now);
                    ShiftTimes(data, rules, reg.Name, -now);
                    if (component is DamageableComponent damage && damage.TotalDamage > 0)
                        data["damage"] = _serialization.WriteValue(damage.Damage, context: context, notNullableOverride: true);
                    ResetFields(data, rules, reg.Name);
                    RemoveExternalLinks(data);
                    if (data.Count == 0 && defaults != null)
                        continue;
                }
                data.InsertAt(0, "type", new ValueDataNode(reg.Name));
                components.Add(data);
            }
            catch (Exception e)
            {
                throw new InvalidDataException($"Couldn't write {prototype?.ID ?? "unprototyped"}.{reg.Name}.", e);
            }
        }
        node.Add("components", components);
        if (prototype == null)
            return;
        var missing = new SequenceDataNode();
        foreach (var (name, entry) in prototype.Components)
        {
            if (!TryComp(uid, entry.Component.GetType(), out var component) || component.LifeStage >= ComponentLifeStage.Stopping)
                missing.Add(new ValueDataNode(name));
        }
        if (missing.Count != 0)
            node.Add("missingComponents", missing);
    }

    private List<(string Key, MemberInfo Member)> RuntimeFields(Type type)
    {
        if (!_runtimeFields.TryGetValue(type, out var members))
        {
            members = [];
            foreach (var member in type.GetMembers(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (member is not (FieldInfo or PropertyInfo) ||
                    member.GetCustomAttribute<DataFieldAttribute>() is not { ReadOnly: false } field)
                    continue;
                var valueType = member is FieldInfo info ? info.FieldType : ((PropertyInfo) member).PropertyType;
                if (field.CustomTypeSerializer != typeof(TimeOffsetSerializer) && valueType != typeof(ItemSlot) &&
                    valueType != typeof(EntityUid) && valueType != typeof(EntityUid?))
                    continue;
                members.Add((field.Tag ?? char.ToLowerInvariant(member.Name[0]) + member.Name[1..], member));
            }
            _runtimeFields.Add(type, members);
        }
        return members;
    }

    private static object? FieldValue(IComponent component, MemberInfo member) =>
        member is FieldInfo field ? field.GetValue(component) : ((PropertyInfo) member).GetValue(component);

    private void WriteRuntimeFields(EntitySerializer context, MappingDataNode node, MappingDataNode data,
        IComponent component, string type, TimeSpan now)
    {
        if (component is StatusEffectsComponent status && status.ActiveEffects.Count != 0)
        {
            var effects = new MappingDataNode();
            foreach (var (key, effect) in status.ActiveEffects)
            {
                var (start, end) = effect.Cooldown;
                var state = new MappingDataNode
                {
                    { "start", _serialization.WriteValue((start - now).Ticks) },
                    { "end", _serialization.WriteValue((end - now).Ticks) },
                    { "refresh", _serialization.WriteValue(effect.CooldownRefresh) },
                };
                if (effect.RelevantComponent != null)
                    state.Add("component", new ValueDataNode(effect.RelevantComponent));
                effects.Add(key, state);
            }
            node.Add("effects", effects);
        }
        if (component is ItemSlotsComponent slots)
        {
            var locks = new MappingDataNode();
            foreach (var (id, entry) in slots.Slots)
                locks.Add(id, new ValueDataNode(entry.Locked ? "true" : "false"));
            node.Add("slots", locks);
        }
        foreach (var (name, member) in RuntimeFields(component.GetType()))
        {
            var value = FieldValue(component, member);
            if (value is TimeSpan time && node.Has("mapInit"))
                data[name] = new ValueDataNode((time - now).TotalSeconds.ToString(CultureInfo.InvariantCulture));
            if (value is not ItemSlot { ContainerSlot: { } slot })
                continue;
            if (!node.TryGet<SequenceDataNode>("bindings", out var bindings))
                node.Add("bindings", bindings = new SequenceDataNode());
            bindings.Add(new MappingDataNode
            {
                { "type", type }, { "field", name }, { "owner", Id(context.YamlUidMap[slot.Owner]) }, { "slot", slot.ID },
            });
        }
    }

    private void ShiftTimes(MappingDataNode data, CharacterPersistenceRulesPrototype rules, string type, TimeSpan? delta)
    {
        if (!rules.RelativeTimes.TryGetValue(type, out var fields))
            return;
        foreach (var field in fields)
        {
            var split = field.IndexOf(".*.", StringComparison.Ordinal);
            if (split < 0)
                Shift(data, field);
            else if (data.TryGet<MappingDataNode>(field[..split], out var entries))
            {
                foreach (var (_, entry) in entries)
                    Shift((MappingDataNode) entry, field[(split + 3)..]);
            }
        }
        void Shift(MappingDataNode mapping, string field)
        {
            if (delta == null)
                mapping.Remove(field);
            else if (mapping.TryGet<ValueDataNode>(field, out var value) && !value.IsNull)
                mapping[field] = _serialization.WriteValue(_serialization.Read<TimeSpan>(value) + delta.Value);
        }
    }

    private static void ResetFields(MappingDataNode component, CharacterPersistenceRulesPrototype rules, string type)
    {
        if (rules.ResetFields.TryGetValue(type, out var reset))
        {
            foreach (var key in reset)
                component.Remove(key);
        }
    }

    private sealed class CatalogWriter : ITypeWriter<HashSet<ListingDataWithCostModifiers>>
    {
        public DataNode Write(ISerializationManager manager, HashSet<ListingDataWithCostModifiers> listings,
            IDependencyCollection dependencies, bool alwaysWrite = false, ISerializationContext? context = null)
        {
            var changes = new SequenceDataNode();
            foreach (var listing in listings)
            {
                if (listing.PurchaseAmount == 0 && !listing.IsCostModified && listing.ProductActionEntity == null)
                    continue;
                var entry = new MappingDataNode { { "id", listing.ID }, { "purchaseAmount", Id(listing.PurchaseAmount) } };
                if (listing.IsCostModified)
                    entry.Add("costModifiersBySourceId", manager.WriteValue(listing.CostModifiersBySourceId, context: context, notNullableOverride: true));
                if (listing.ProductActionEntity is { } action)
                    entry.Add("productActionEntity", manager.WriteValue(action, context: context));
                changes.Add(entry);
            }
            return changes;
        }
    }

    private sealed class CoordinatesWriter(EntitySerializer context) : ITypeWriter<EntityCoordinates>
    {
        public DataNode Write(ISerializationManager manager, EntityCoordinates value, IDependencyCollection dependencies,
            bool alwaysWrite = false, ISerializationContext? serializationContext = null)
        {
            if (!context.YamlUidMap.TryGetValue(value.EntityId, out var id))
                return context.InvalidNode;
            return new MappingDataNode
            {
                { "entityId", Id(id) },
                { "position", manager.WriteValue(value.Position, context: context) },
            };
        }
    }

    private static void RemoveExternalLinks(DataNode node)
    {
        switch (node)
        {
            case MappingDataNode mapping:
                List<string>? removed = null;
                foreach (var (key, child) in mapping)
                {
                    if (child.Tag == External)
                        (removed ??= []).Add(key);
                    else
                        RemoveExternalLinks(child);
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
                    if (sequence[i].Tag == External)
                        sequence.RemoveAt(i);
                    else
                        RemoveExternalLinks(sequence[i]);
                }
                break;
        }
    }
}
