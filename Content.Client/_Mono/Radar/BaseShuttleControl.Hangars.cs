using System.Numerics;
using System.Runtime.InteropServices;
using Content.Client._Mono.Radar;
using Robust.Client.Graphics;

namespace Content.Client.Shuttles.UI;

public partial class BaseShuttleControl
{
    internal sealed class HangarRadarMesh
    {
        public List<Vector2> Fill = new();
        public List<Vector2> Stripes = new();
    }

    private static void DrawHangarDeck(DrawingHandleScreen handle, Matrix3x2 gridToView,
        RadarGridCacheSystem.Hull hull, Color iffColor, Color background)
    {
        if (hull.Hangar is not { } mesh)
            return;

        var previous = handle.GetTransform();
        handle.SetTransform(gridToView * previous);
        DrawHangarVertices(handle, DrawPrimitiveTopology.TriangleList, mesh.Fill, background);
        DrawHangarVertices(handle, DrawPrimitiveTopology.TriangleList, mesh.Fill, iffColor.WithAlpha(0.21f));

        if (Vector2.TransformNormal(Vector2.UnitX, gridToView).LengthSquared() >= 4f)
            DrawHangarVertices(handle, DrawPrimitiveTopology.LineList, mesh.Stripes, iffColor.WithAlpha(0.42f));

        handle.SetTransform(previous);
    }

    private static void DrawHangarVertices(DrawingHandleScreen handle, DrawPrimitiveTopology topology, List<Vector2> vertices, Color color)
    {
        var fill = CollectionsMarshal.AsSpan(vertices);
        const int batch = 1536;
        for (var i = 0; i < fill.Length; i += batch)
            handle.DrawPrimitives(topology, fill.Slice(i, Math.Min(batch, fill.Length - i)), color);
    }

    private static bool SetHangarPatch(RadarGridCacheSystem.Hull hull, Vector2i patch, ulong tiles)
    {
        if (tiles == 0)
            return hull.HangarPatches?.Remove(patch) == true;

        var patches = hull.HangarPatches ??= new Dictionary<Vector2i, ulong>();
        if (patches.TryGetValue(patch, out var old) && old == tiles)
            return false;

        patches[patch] = tiles;
        return true;
    }

    private static void RebuildHangarRadarMesh(RadarGridCacheSystem.Hull hull, ushort tileSize)
    {
        if (hull.HangarPatches is not { Count: > 0 } patches)
        {
            hull.Hangar = null;
            return;
        }

        var mesh = hull.Hangar ??= new HangarRadarMesh();
        mesh.Fill.Clear();
        mesh.Stripes.Clear();
        const int size = RadarGridCacheSystem.PatchSize;
        bool HasTile(int x, int y)
        {
            const int mask = size - 1;
            var shift = BitOperations.Log2((uint) size);
            var patch = new Vector2i(x >> shift, y >> shift);
            var bit = (y & mask) * size + (x & mask);
            return patches.TryGetValue(patch, out var bits) && (bits & (1UL << bit)) != 0;
        }

        bool SameRow(int left, int right, int y)
        {
            if (HasTile(left - 1, y) || HasTile(right, y))
                return false;
            for (var x = left; x < right; x++)
            {
                if (!HasTile(x, y))
                    return false;
            }
            return true;
        }

        foreach (var (patch, tiles) in patches)
        {
            var origin = patch * size;
            for (var bits = tiles; bits != 0; bits &= bits - 1)
            {
                var index = BitOperations.TrailingZeroCount(bits);
                var x = origin.X + index % size;
                var y = origin.Y + index / size;
                if (((x - y) & 1) == 0 && !HasTile(x - 1, y - 1))
                {
                    var length = 1;
                    while (HasTile(x + length, y + length))
                        length++;
                    mesh.Stripes.Add(new Vector2(x, y) * tileSize);
                    mesh.Stripes.Add(new Vector2(x + length, y + length) * tileSize);
                }

                if (HasTile(x - 1, y))
                    continue;
                var right = x + 1;
                while (HasTile(right, y))
                    right++;
                if (SameRow(x, right, y - 1))
                    continue;
                var top = y + 1;
                while (SameRow(x, right, top))
                    top++;
                AddHangarQuad(mesh.Fill, new Box2i(x, y, right, top), tileSize);
            }
        }
    }

    private static void AddHangarQuad(List<Vector2> fill, Box2i area, ushort tileSize)
    {
        var bl = new Vector2(area.Left, area.Bottom) * tileSize;
        var tr = new Vector2(area.Right, area.Top) * tileSize;
        fill.Add(bl);
        fill.Add(new Vector2(bl.X, tr.Y));
        fill.Add(tr);
        fill.Add(bl);
        fill.Add(tr);
        fill.Add(new Vector2(tr.X, bl.Y));
    }
}
