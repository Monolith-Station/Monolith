using System.Numerics;
using System.Runtime.InteropServices;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Explosion;

public sealed class ExplosionFront(IPrototypeManager prototypes) : IDisposable
{
    private const string ShaderId = "MonoExplosion";
    private List<ShaderInstance> _shaders = new();
    private int _used;
    private Dictionary<Vector2i, byte> _cells = new();
    private List<DrawVertexUV2DColor> _vertices = new(384);

    private Matrix3x2 _viewRotation;

    public void BeginFrame(Angle rotation)
    {
        _used = 0;
        _viewRotation = Matrix3Helpers.CreateRotation(rotation);
    }

    public ShaderInstance BeginBlast(float age, float cooling, float progress, float radius, float fireStrength, Color? tint)
    {
        if (_used == _shaders.Count)
            _shaders.Add(prototypes.Index<ShaderPrototype>(ShaderId).InstanceUnique());
        var shader = _shaders[_used++];
        shader.SetParameter("age", age);
        shader.SetParameter("cooling", cooling);
        shader.SetParameter("progress", progress);
        shader.SetParameter("radius", radius);
        shader.SetParameter("fire_strength", fireStrength);
        shader.SetParameter("tint", tint ?? Color.White);
        return shader;
    }

    public void AddTile(Vector2i tile)
    {
        Mark(tile, 1);
        Mark(tile - new Vector2i(1, 0), 2);
        Mark(tile - new Vector2i(0, 1), 4);
        Mark(tile - Vector2i.One, 8);
    }

    private void Mark(Vector2i cell, byte corner)
    {
        _cells[cell] = (byte) (_cells.GetValueOrDefault(cell) | corner);
    }

    public bool IsInterior(Vector2i tile)
    {
        return _cells.GetValueOrDefault(tile) == 15 &&
               _cells.GetValueOrDefault(tile - Vector2i.One) == 15 &&
               _cells.GetValueOrDefault(tile - new Vector2i(1, 0)) == 15 &&
               _cells.GetValueOrDefault(tile - new Vector2i(0, 1)) == 15;
    }

    public void Draw(DrawingHandleWorld handle, Vector2 origin, float tileSize, Matrix3x2 world)
    {
        var rotation = world * _viewRotation;
        var dx = Vector2.UnitX * tileSize;
        var dy = Vector2.UnitY * tileSize;
        var du = Vector2.TransformNormal(dx, rotation);
        var dv = Vector2.TransformNormal(dy, rotation);
        foreach (var (cell, mask) in _cells)
        {
            var weights = new Color(mask & 1, (mask >> 1) & 1, (mask >> 2) & 1, (mask >> 3) & 1);
            var p = (cell + Vector2Helpers.Half) * tileSize;
            var uv = Vector2.TransformNormal(p - origin, rotation);
            var a = new DrawVertexUV2DColor(p, uv, weights) { UV2 = Vector2.Zero };
            var b = new DrawVertexUV2DColor(p + dx, uv + du, weights) { UV2 = Vector2.UnitX };
            var c = new DrawVertexUV2DColor(p + dx + dy, uv + du + dv, weights) { UV2 = Vector2.One };
            var d = new DrawVertexUV2DColor(p + dy, uv + dv, weights) { UV2 = Vector2.UnitY };
            _vertices.Add(a);
            _vertices.Add(b);
            _vertices.Add(c);
            _vertices.Add(a);
            _vertices.Add(c);
            _vertices.Add(d);
            if (_vertices.Count >= 6144)
                Flush(handle);
        }
        Flush(handle);
        _cells.Clear();
    }

    private void Flush(DrawingHandleWorld handle)
    {
        if (_vertices.Count == 0)
            return;
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White, CollectionsMarshal.AsSpan(_vertices));
        _vertices.Clear();
    }

    public void Dispose()
    {
        foreach (var shader in _shaders)
            shader.Dispose();
        _shaders.Clear();
    }
}
