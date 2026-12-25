using Content.Client.Shuttles.UI;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Radar;

public sealed partial class RadarGridCacheSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private IGameTiming _timing = default!;

    internal const int PatchSize = 8;
    private Dictionary<EntityUid, Hull> _hulls = new();
    private TimeSpan _nextCleanup;

    internal sealed class Hull
    {
        public GridDrawData Mesh = new();
        public BaseShuttleControl.HangarRadarMesh? Hangar;
        public Dictionary<Vector2i, ulong>? HangarPatches;
        public Dictionary<Vector2i, GridDrawData> Patches = new();
        public HashSet<Vector2i> Dirty = new();
        public TimeSpan LastDraw;
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<TileChangedEvent>(OnTileChanged);
    }

    private void OnTileChanged(ref TileChangedEvent ev)
    {
        if (!_hulls.TryGetValue(ev.Entity.Owner, out var hull))
            return;

        foreach (var change in ev.Changes)
        {
            var tile = change.GridIndices;
            var patch = SharedMapSystem.GetChunkIndices(tile, PatchSize);
            hull.Dirty.Add(patch);
            var local = tile - patch * PatchSize;
            if (local.X == 0)
                hull.Dirty.Add(patch - Vector2i.Right);
            if (local.X == PatchSize - 1)
                hull.Dirty.Add(patch + Vector2i.Right);
            if (local.Y == 0)
                hull.Dirty.Add(patch - Vector2i.Up);
            if (local.Y == PatchSize - 1)
                hull.Dirty.Add(patch + Vector2i.Up);
        }
    }

    internal Hull GetHull(Entity<MapGridComponent> grid)
    {
        if (!_hulls.TryGetValue(grid.Owner, out var hull))
            _hulls.Add(grid.Owner, hull = new Hull());
        hull.LastDraw = _timing.CurTime;
        if (hull.Dirty.Count == 0 && (hull.Mesh.LastBuild != grid.Comp.LastTileModifiedTick || hull.Patches.Count == 0))
        {
            hull.Dirty.UnionWith(hull.Patches.Keys);
            var tiles = _maps.GetAllTiles(grid.Owner, grid.Comp);
            while (tiles.MoveNext(out var tile))
                hull.Dirty.Add(SharedMapSystem.GetChunkIndices(tile.Value.GridIndices, PatchSize));
        }
        return hull;
    }

    public override void Update(float frameTime)
    {
        if (_timing.CurTime < _nextCleanup)
            return;
        _nextCleanup = _timing.CurTime + TimeSpan.FromSeconds(5);
        foreach (var (grid, hull) in _hulls)
        {
            if (!Exists(grid) || (_timing.CurTime - hull.LastDraw).TotalSeconds > 10)
                _hulls.Remove(grid);
        }
    }
}
