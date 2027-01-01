using System.Numerics;
using System.Runtime.InteropServices;
using Content.Client._Mono.Radar;
using Content.Shared.Maps;
using Robust.Client.Graphics;
using Robust.Shared.Map.Components;

namespace Content.Client.Shuttles.UI;

public partial class BaseShuttleControl
{
    private List<(Matrix3x2 View, GridDrawData Mesh, Color Color)> _pendingHullFills = new();

    protected void FlushHullFills(DrawingHandleScreen handle)
    {
        foreach (var (view, mesh, color) in _pendingHullFills)
        {
            DrawGridMesh(handle, view, mesh, color, true);
        }
        _pendingHullFills.Clear();
    }

    private const int ColdPatchesPerFrame = 64;
    protected bool BudgetColdHulls;
    private uint _patchFrame = uint.MaxValue;
    private int _remainingPatches;

    private protected RadarGridCacheSystem.Hull GetRadarHull(Entity<MapGridComponent> grid)
    {
        if (BudgetColdHulls && _patchFrame != Timing.CurFrame)
        {
            _patchFrame = Timing.CurFrame;
            _remainingPatches = ColdPatchesPerFrame;
        }

        var hull = _radarCache.GetHull(grid, !BudgetColdHulls || _remainingPatches > 0);
        var count = hull.Dirty.Count;
        if (BudgetColdHulls && !hull.Ready)
        {
            count = Math.Min(_remainingPatches, count);
            _remainingPatches -= count;
        }
        if (count > 0)
            RebuildPatches(grid, hull, count);

        return hull;
    }

    protected void DrawGrid(DrawingHandleScreen handle, Matrix3x2 gridToView, Entity<MapGridComponent> grid,
        Color color, float alpha = 0.01f, bool drawFill = false)
    {
        var hull = GetRadarHull(grid);
        GridData[grid.Owner] = hull.Mesh;
        if (!drawFill)
        {
            DrawGridMesh(handle, gridToView, hull.Mesh, color, false);
            return;
        }

        var meshColor = Color.ToSrgb(Color.InterpolateBetween(BackingColor, color, alpha)).WithAlpha(1f);
        DrawHangarDeck(handle, gridToView, hull, color, meshColor);
        if (hull.Mesh.EdgeIndex != 0)
            _pendingHullFills.Add((gridToView, hull.Mesh, meshColor));
    }

    internal static void DrawGridMesh(DrawingHandleScreen handle, Matrix3x2 gridToView, GridDrawData mesh, Color color, bool drawFill)
    {
        var vertices = CollectionsMarshal.AsSpan(mesh.Vertices);
        var data = drawFill ? vertices[..mesh.EdgeIndex] : vertices[mesh.EdgeIndex..];
        var topology = drawFill ? DrawPrimitiveTopology.TriangleList : DrawPrimitiveTopology.LineList;
        var previous = handle.GetTransform();
        handle.SetTransform(gridToView * previous);
        const int batch = 3072;
        for (var i = 0; i < data.Length; i += batch)
            handle.DrawPrimitives(topology, data.Slice(i, Math.Min(batch, data.Length - i)), color);
        handle.SetTransform(previous);
    }

    private static void BuildPatchFill(Dictionary<Vector2i, ContentTileDefinition> tiles, GridDrawData mesh,
        Vector2i min, Vector2i max, float tileSize, int skipTile)
    {
        var vertices = mesh.Vertices;
        for (var y = min.Y; y < max.Y; y++)
        {
            for (var x = min.X; x < max.X; x++)
            {
                var index = new Vector2i(x, y);
                if (!tiles.TryGetValue(index, out var def) || def.TileId == skipTile)
                    continue;

                var bl = (Vector2) index * tileSize;
                if (FullTile(def))
                {
                    while (x + 1 < max.X && tiles.TryGetValue(new Vector2i(x + 1, y), out var next) &&
                           next.TileId != skipTile && FullTile(next))
                        x++;
                    var tr = new Vector2(x + 1, y + 1) * tileSize;
                    vertices.Add(bl);
                    vertices.Add(new Vector2(bl.X, tr.Y));
                    vertices.Add(tr);
                    vertices.Add(bl);
                    vertices.Add(tr);
                    vertices.Add(new Vector2(tr.X, bl.Y));
                    continue;
                }

                // since our shape has to be convex, just draw it by taking our first vertex as origin
                var origin = bl + def.Vertices[0] * tileSize;
                var prev = bl + def.Vertices[1] * tileSize;
                for (var i = 2; i < def.Vertices.Count; i++)
                {
                    var vert = bl + def.Vertices[i] * tileSize;
                    vertices.Add(origin);
                    vertices.Add(prev);
                    vertices.Add(vert);
                    prev = vert;
                }
            }
        }
    }

    private static bool FullTile(ContentTileDefinition def)
    {
        var points = def.Vertices;
        return points.Count == 4 && points[0] == Vector2.Zero && points[1] == Vector2.UnitY &&
               points[2] == Vector2.One && points[3] == Vector2.UnitX;
    }

    private void CombinePatches(Entity<MapGridComponent> grid, RadarGridCacheSystem.Hull hull)
    {
        var mesh = hull.Mesh;
        mesh.Vertices.Clear();
        foreach (var patch in hull.Patches.Values)
        {
            for (var i = 0; i < patch.EdgeIndex; i++)
                mesh.Vertices.Add(patch.Vertices[i]);
        }
        mesh.EdgeIndex = mesh.Vertices.Count;
        foreach (var patch in hull.Patches.Values)
        {
            for (var i = patch.EdgeIndex; i < patch.Vertices.Count; i++)
                mesh.Vertices.Add(patch.Vertices[i]);
        }

        _edgeMarkers.Clear();
        _lookup.GetLocalEntitiesIntersecting(grid, grid.Comp.LocalAABB, _edgeMarkers);
        foreach (var edge in _edgeMarkers)
        {
            if (!_xformQuery.TryComp(edge, out var xform))
                continue;
            var coord = xform.Coordinates.Position;
            var rotation = xform.LocalRotation;
            mesh.Vertices.Add(coord + rotation.RotateVec(edge.Comp.Begin) * grid.Comp.TileSize);
            mesh.Vertices.Add(coord + rotation.RotateVec(edge.Comp.End) * grid.Comp.TileSize);
        }
        mesh.LastBuild = grid.Comp.LastTileModifiedTick;
    }
}
