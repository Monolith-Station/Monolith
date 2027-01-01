using Content.Shared._Mono.ShipRepair.Components;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.ShipRepair;

[Serializable, NetSerializable]
internal record struct ShipRepairUpdate(Vector2i Chunk, int Id, NetEntity Original);

public abstract partial class SharedShipRepairSystem
{
    private const int HistorySize = 256;

    protected void RecordRepair(ShipRepairDataComponent data, Vector2i chunk, int id, NetEntity original)
    {
        var entities = data.Chunks[chunk].Entities;
        var spec = entities[id];
        spec.OriginalEntity = original;
        entities[id] = spec;

        if (data.Changes.Count >= 2 * HistorySize)
        {
            data.FullStateTick = data.Changes[HistorySize - 1].Tick;
            data.Changes.RemoveRange(0, HistorySize);
        }

        data.Changes.Add((_timing.CurTick, new ShipRepairUpdate(chunk, id, original)));
    }

    private void OnGetState(Entity<ShipRepairDataComponent> ent, ref ComponentGetState args)
    {
        var data = ent.Comp;
        if (args.FromTick <= data.CreationTick || args.FromTick <= data.FullStateTick || data.Changes.Count == 0)
        {
            args.State = new RepairState(data.Revision, data.ChunkSize, data.EntityPalette, data.Chunks);
            return;
        }

        var start = data.Changes.Count;
        while (start > 0 && data.Changes[start - 1].Tick >= args.FromTick)
            start--;

        var updates = new ShipRepairUpdate[data.Changes.Count - start];
        for (var i = 0; i < updates.Length; i++)
            updates[i] = data.Changes[start + i].Update;

        args.State = new RepairDelta(data.Revision, updates);
    }

    private void OnHandleState(Entity<ShipRepairDataComponent> ent, ref ComponentHandleState args)
    {
        var data = ent.Comp;
        switch (args.Current)
        {
            case RepairState state:
                data.Revision = state.Revision;
                data.ChunkSize = state.ChunkSize;
                data.EntityPalette = state.Palette;
                data.Chunks = new(state.Chunks);
                break;
            case RepairDelta delta:
                delta.Apply(data.Revision, data.Chunks);
                break;
        }
    }

    [Serializable, NetSerializable]
    private sealed class RepairState(uint revision, int chunkSize, List<EntProtoId> palette, Dictionary<Vector2i, ShipRepairChunk> chunks) : ComponentState
    {
        public uint Revision = revision;
        public int ChunkSize = chunkSize;
        public List<EntProtoId> Palette = palette;
        public Dictionary<Vector2i, ShipRepairChunk> Chunks = chunks;
    }

    [Serializable, NetSerializable]
    private sealed class RepairDelta(uint revision, ShipRepairUpdate[] updates) : ComponentState, IComponentDeltaState<RepairState>
    {
        public uint Revision = revision;
        public ShipRepairUpdate[] Updates = updates;

        public void Apply(uint revision, Dictionary<Vector2i, ShipRepairChunk> chunks)
        {
            if (Revision != revision)
                return;

            ShipRepairChunk? copy = null;
            foreach (var update in Updates)
            {
                if (!chunks.TryGetValue(update.Chunk, out var chunk)
                    || !chunk.Entities.TryGetValue(update.Id, out var spec)
                    || spec.OriginalEntity == update.Original)
                    continue;

                if (copy == null || chunk != copy)
                {
                    copy = new ShipRepairChunk
                    {
                        Tiles = chunk.Tiles,
                        NextUid = chunk.NextUid,
                        Entities = new(chunk.Entities),
                    };
                    chunks[update.Chunk] = copy;
                }

                spec.OriginalEntity = update.Original;
                copy.Entities[update.Id] = spec;
            }
        }

        public void ApplyToFullState(RepairState state) => Apply(state.Revision, state.Chunks);

        public RepairState CreateNewFullState(RepairState state)
        {
            var result = new RepairState(state.Revision, state.ChunkSize, state.Palette, new(state.Chunks));
            ApplyToFullState(result);
            return result;
        }
    }
}
