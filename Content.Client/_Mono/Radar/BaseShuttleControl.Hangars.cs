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
        RadarGridCacheSystem.Hull hull, Color iffColor)
    {
        if (hull.Hangar is not { } mesh)
            return;

        var previous = handle.GetTransform();
        handle.SetTransform(gridToView * previous);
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
        foreach (var (patch, tiles) in patches)
        {
            var origin = patch * size;
            if (tiles == ulong.MaxValue)
            {
                AddHangarPattern(mesh, new Box2i(origin, origin + new Vector2i(size, size)), tileSize);
                continue;
            }

            for (var y = 0; y < size; y++)
            {
                var row = (byte) (tiles >> (y * size));
                for (var x = 0; x < size; x++)
                {
                    if ((row & (1 << x)) == 0)
                        continue;

                    var left = x;
                    while (x + 1 < size && (row & (1 << (x + 1))) != 0)
                        x++;

                    var area = new Box2i(origin + new Vector2i(left, y), origin + new Vector2i(x + 1, y + 1));
                    AddHangarPattern(mesh, area, tileSize);
                }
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

    private static void AddHangarPattern(HangarRadarMesh mesh, Box2i area, ushort tileSize)
    {
        AddHangarQuad(mesh.Fill, area, tileSize);
        const int spacing = 2;
        var first = (area.Bottom - area.Right) / spacing * spacing;
        var last = area.Top - area.Left;
        for (var offset = first; offset < last; offset += spacing)
        {
            var left = Math.Max(area.Left, area.Bottom - offset);
            var right = Math.Min(area.Right, area.Top - offset);
            if (left >= right)
                continue;

            mesh.Stripes.Add(new Vector2(left, left + offset) * tileSize);
            mesh.Stripes.Add(new Vector2(right, right + offset) * tileSize);
        }
    }
}
