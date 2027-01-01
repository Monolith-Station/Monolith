using System.Linq;
using Content.Server.Construction.Components;
using Content.Shared.Access.Components;
using Content.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorPoiPersistenceSystem
{
    private const string LegacyBoard = "PoiDoorBoard";

    private MappingDataNode? LegacyFills(EntityPrototype prototype, PartSlots slots)
    {
        if (!prototype.TryComp<ContainerFillComponent>(out var fill, Factory) ||
            !prototype.TryComp<ConstructionComponent>(out var construction, Factory))
            return null;

        MappingDataNode? defaults = null;
        foreach (var id in slots.For(construction))
        {
            if (fill.Containers.TryGetValue(id, out var items))
                (defaults ??= new()).Add(id, _serialization.WriteValue(items, notNullableOverride: true));
        }
        return defaults;
    }

    private void MigrateInlineBoards(MappingDataNode data)
    {
        var groups = data.Get<SequenceDataNode>("entities");
        var uid = groups.Cast<MappingDataNode>().SelectMany(g => g.Get<SequenceDataNode>("entities").Cast<MappingDataNode>())
            .Max(e => e.Get<ValueDataNode>("uid").AsInt());
        var boards = new Dictionary<string, SequenceDataNode>();
        foreach (MappingDataNode group in groups)
        {
            if (!group.TryGet<ValueDataNode>("proto", out var proto) || string.IsNullOrWhiteSpace(proto.Value) ||
                ResolveSavedEntity(proto.Value) is not { } owner || !owner.TryComp<AccessReaderComponent>(out var reader, Factory) ||
                reader.ContainerAccessProvider is not { } slot)
                continue;

            foreach (MappingDataNode entity in group.Get<SequenceDataNode>("entities"))
            {
                if (!entity.TryGet<SequenceDataNode>("components", out var components) ||
                    components.Cast<MappingDataNode>().FirstOrDefault(c => c.Get<ValueDataNode>("type").Value == LegacyBoard) is not { } saved)
                    continue;

                components.Remove(saved);
                var containers = _prototypes.GetPrototypeData(owner)["ContainerContainer"].Get<MappingDataNode>("containers").Copy();
                GetOrAddComponent(entity, "ContainerContainer")["containers"] = containers;
                if (!saved.TryGet<ValueDataNode>("board", out var board))
                    continue;

                var id = new ValueDataNode((++uid).ToString());
                if (containers[slot] is not MappingDataNode container)
                    containers[slot] = container = new MappingDataNode { Tag = containers[slot].Tag };
                container["ents"] = new SequenceDataNode(id);
                saved.Remove("board");
                saved["type"] = new ValueDataNode("AccessReader");
                saved.TryAdd("access", new SequenceDataNode());
                saved.TryAdd("denyTags", new SequenceDataNode());
                saved.TryAdd("enabled", new ValueDataNode("true"));
                var transform = new MappingDataNode { { "type", "Transform" }, { "parent", entity["uid"] } };
                if (!boards.TryGetValue(board.Value, out var entries))
                    boards[board.Value] = entries = new SequenceDataNode();
                entries.Add(new MappingDataNode { { "uid", id }, { "components", new SequenceDataNode(transform, saved) } });
            }
        }

        foreach (var (proto, entries) in boards)
            groups.Add(new MappingDataNode { { "proto", proto }, { "entities", entries } });
    }
}
