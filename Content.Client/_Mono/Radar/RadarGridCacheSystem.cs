using Content.Client.Shuttles.UI;
using Content.Shared._Mono.Hangars;
using Robust.Shared.GameStates;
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
        public HashSet<Vector2i>? Blocked;
        public bool RefreshBlocked = true;
        public bool Scanned;
        public bool Ready;
        public TimeSpan LastDraw;
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<TileChangedEvent>(OnTileChanged);
        SubscribeLocalEvent<HangarDeckComponent, AfterAutoHandleStateEvent>(OnDeckState);
    }

    private void OnDeckState(Entity<HangarDeckComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        if (_hulls.TryGetValue(ent.Owner, out var hull))
            hull.RefreshBlocked = true;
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

    internal Hull GetHull(Entity<MapGridComponent> grid, bool startBuild)
    {
        if (!_hulls.TryGetValue(grid.Owner, out var hull))
            _hulls.Add(grid.Owner, hull = new Hull());
        hull.LastDraw = _timing.CurTime;
        if (!startBuild && !hull.Scanned)
            return hull;

        if (hull.RefreshBlocked || hull.Blocked != null && !HasComp<HangarDeckComponent>(grid.Owner))
        {
            hull.RefreshBlocked = false;
            var blocked = CompOrNull<HangarDeckComponent>(grid.Owner)?.BlockedTiles;
            if (hull.Blocked != null || blocked is { Count: > 0 })
            {
                hull.Blocked ??= new();
                if (blocked != null)
                    hull.Blocked.SymmetricExceptWith(blocked);
                foreach (var cell in hull.Blocked)
                    hull.Dirty.Add(SharedMapSystem.GetChunkIndices(cell, PatchSize));

                hull.Blocked.Clear();
                if (blocked is { Count: > 0 })
                    hull.Blocked.UnionWith(blocked);
                else
                    hull.Blocked = null;
            }
        }
        if (!hull.Scanned || hull.Dirty.Count == 0 && hull.Mesh.LastBuild != grid.Comp.LastTileModifiedTick)
        {
            hull.Scanned = true;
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
