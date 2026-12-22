using Content.Shared.Parallax.Biomes;
using Content.Shared.Tag;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private void IndexLoadedEntities(Entity<BiomeComponent> ent, ref ComponentStartup args)
    {
        if (TryComp<MapGridComponent>(ent, out var grid) && !grid.NetSyncEnabled && HasComp<MapComponent>(ent))
            IndexGround(ent, grid);

        var chunks = new HashSet<Vector2i>(ent.Comp.LoadedChunks);
        chunks.UnionWith(ent.Comp.LoadedEntities.Keys);
        chunks.UnionWith(ent.Comp.LoadedDecals.Keys);
        foreach (var chunk in chunks)
            ent.Comp.UnloadQueue.Enqueue(chunk);
        foreach (var (chunk, loaded) in ent.Comp.LoadedEntities)
            foreach (var uid in loaded.Keys)
                ent.Comp.EntityChunks[uid] = chunk;
    }

    private void OnEntityTerminating(ref EntityTerminatingEvent ev)
    {
        var uid = ev.Entity.Owner;
        if (_xformQuery.TryGetComponent(uid, out var xform) && xform.GridUid is { } grid &&
            _biomeQuery.TryGetComponent(grid, out var biome) &&
            biome.EntityChunks.Remove(uid, out var chunk) &&
            biome.LoadedEntities.TryGetValue(chunk, out var loaded) && loaded.Remove(uid, out var tile))
        {
            biome.InitialState.Remove(uid);
            biome.ModifiedTiles.GetOrNew(chunk).Add(tile);
        }
    }

    private void IndexGround(Entity<BiomeComponent> ent, MapGridComponent grid)
    {
        var ground = ent.Comp.Ground = new Dictionary<Vector2i, GroundChunk>();
        foreach (var tile in _mapSystem.GetAllTiles(ent, grid))
            Record(tile.GridIndices, tile.Tile);
        foreach (var modified in ent.Comp.ModifiedTiles.Values)
        foreach (var index in modified)
            if (!_mapSystem.TryGetTile(grid, index, out var tile) || tile.IsEmpty)
                Record(index, Tile.Empty);

        void Record(Vector2i index, Tile tile)
        {
            var origin = ChunkOrigin(index);
            if (!ground.TryGetValue(origin, out var chunk))
                ground[origin] = chunk = new GroundChunk(0, new());
            chunk.Overrides![CellOffset(index - origin)] = tile;
        }
    }

    private void OnTerrainChanged(Entity<BiomeComponent> ent, ref TileChangedEvent args)
    {
        if (ent.Comp.Ground is not { } ground || args.Changes.Length == 0)
            return;

        var mode = ent.Comp.WriteMode;
        ent.Comp.WriteMode = GroundWrite.Edit;
        if (mode != GroundWrite.Edit)
        {
            var origin = ChunkOrigin(args.Changes[0].GridIndices);
            var (natural, edits) = ground.GetValueOrDefault(origin);
            if (edits != null)
                edits = new(edits);
            foreach (var change in args.Changes)
            {
                var offset = CellOffset(change.GridIndices - origin);
                var bit = 1UL << offset;
                natural = mode == GroundWrite.Generate ? natural | bit : natural & ~bit;
                edits?.Remove(offset);
            }
            var chunk = new GroundChunk(natural, edits is { Count: > 0 } ? edits : null);
            if (chunk.Empty)
                ground.Remove(origin);
            else
                ground[origin] = chunk;
            RecordChange(ent.Comp, origin);
        }
        else
        {
            var changed = _tilePool.Get();
            foreach (var change in args.Changes)
            {
                var origin = ChunkOrigin(change.GridIndices);
                var offset = CellOffset(change.GridIndices - origin);
                var (natural, edits) = ground.GetValueOrDefault(origin);
                if (changed.Add(origin))
                {
                    edits = edits == null ? new() : new(edits);
                    RecordChange(ent.Comp, origin);
                }
                edits![offset] = change.NewTile;
                ground[origin] = new GroundChunk(natural & ~(1UL << offset), edits);
            }
            _tilePool.Return(changed);
        }
        Dirty(ent);
    }

    private bool SameState(IComponent left, IComponent right) =>
        left is TagComponent a && right is TagComponent b
            ? a.NetSyncEnabled == b.NetSyncEnabled && _biomeSerialization.DataFieldEquals(a.Tags, b.Tags)
            : _biomeSerialization.DataFieldEquals(left, right);

    private void RecordInitialState(EntityUid uid, BiomeComponent biome)
    {
        if (Prototype(uid) is not { } prototype)
            return;

        try
        {
            var initial = new List<IComponent>(EntityManager.ComponentCount(uid));
            foreach (var component in EntityManager.GetComponents(uid))
            {
                var registration = Factory.GetRegistration(component.GetType());
                if (registration.Unsaved || component is TransformComponent)
                    continue;

                if (prototype.Components.TryGetValue(registration.Name, out var entry) &&
                    SameState(component, entry.Component))
                    initial.Add(entry.Component);
                else
                    initial.Add(_biomeSerialization.CreateCopy(component, skipHook: true, notNullableOverride: true));
            }
            biome.InitialState[uid] = initial;
        }
        catch (Exception e)
        {
            Log.Debug($"Retaining {ToPrettyString(uid)}: {e.Message}");
        }
    }

    private bool IsPristine(EntityUid uid, BiomeComponent biome)
    {
        if (!biome.InitialState.TryGetValue(uid, out var initial))
            return false;

        try
        {
            var count = 0;
            foreach (var component in EntityManager.GetComponents(uid))
                if (component is not TransformComponent && !Factory.GetRegistration(component.GetType()).Unsaved)
                    count++;
            if (count != initial.Count)
                return false;

            foreach (var component in initial)
                if (!EntityManager.TryGetComponent(uid, component.GetType(), out var current) ||
                    !SameState(current, component))
                    return false;
            return true;
        }
        catch (Exception e)
        {
            Log.Debug($"Retaining {ToPrettyString(uid)}: {e.Message}");
            return false;
        }
    }
}
