using System.Numerics;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared;
using Robust.Shared.ComponentTrees;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Fold;

public sealed partial class FoldSystem
{
    [Dependency] private LightTreeSystem _lights = default!;
    [Dependency] private OccluderSystem _walls = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IResourceCache _resources = default!;

    private sealed class LightOverlay(FoldSystem system) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.BeforeLighting;
        protected override void Draw(in OverlayDrawArgs args) => system.DrawLights(args);
    }

    private const int Steps = 48;
    private const float HalfWidth = 0.46f;
    private static readonly ProtoId<ShaderPrototype> Projected = "CEZProjectedLight";

    private sealed class Projection
    {
        public readonly DrawVertexUV2DColor[] Strip = new DrawVertexUV2DColor[2 * (Steps + 1)];
        public PointLightComponent Light = default!;
        public Vector2 Axis;
        public float Range;
        public Circle Bounds;
    }

    private readonly List<Projection> _projections = new();
    private readonly List<ShaderInstance> _lightShaders = new();
    private List<(EntityUid Uid, LightTreeComponent Comp)> _trees = new();
    private readonly List<Entity<SharedPointLightComponent, TransformComponent>> _sources = new();
    private readonly List<Entity<OccluderComponent, TransformComponent>> _occluders = new();
    private readonly List<(Vector2 A, Vector2 B)> _edges = new();
    private readonly Vector2[] _directions = new Vector2[Steps + 1];
    private readonly float[] _depths = new float[Steps + 1];
    private uint _lightFrame = uint.MaxValue;
    private MapId _lightMap;
    private MapCoordinates _lightFocus;
    private int _count;

    private void DrawLights(in OverlayDrawArgs args)
    {
        var viewport = args.Viewport;
        if (Faces.Count < 2 || viewport.Eye is not { DrawLight: true } eye)
            return;

        if (_lightFrame != Timing.CurFrame || _lightMap != args.MapId)
        {
            _lightFrame = Timing.CurFrame;
            _lightMap = args.MapId;
            CollectLights(_lightFocus.MapId == args.MapId ? _lightFocus : eye.Position);
        }

        if (_count == 0)
            return;

        var handle = args.WorldHandle;
        var bounds = args.WorldAABB;
        var target = viewport.LightRenderTarget;
        var scale = viewport.RenderScale * (target.Size / (Vector2) viewport.Size);
        handle.RenderInRenderTarget(target, () =>
        {
            handle.SetTransform(target.GetWorldToLocalMatrix(eye, scale));
            for (var i = 0; i < _count; i++)
            {
                var beam = _projections[i];
                if (!beam.Bounds.Intersects(bounds))
                    continue;

                var light = beam.Light;
                var texture = Texture.White;
                if (light.LightMask is { } mask)
                {
                    if (!_prototypes.TryIndex(mask, out var prototype) ||
                        !_resources.TryGetResource<TextureResource>(prototype.MaskPath, out var resource))
                        continue;
                    texture = resource.Texture;
                }

                var shader = Instance(_lightShaders, Projected, i);
                shader.SetParameter("aperture", Texture.White);
                shader.SetParameter("beamAxis", beam.Axis);
                shader.SetParameter("lightColor", light.Color);
                shader.SetParameter("lightRange", beam.Range);
                shader.SetParameter("lightPower", light.Energy);
                shader.SetParameter("lightFalloff", light.Falloff);
                shader.SetParameter("lightCurveFactor", light.CurveFactor);
                shader.SetParameter("projectedRadius", beam.Range);
                shader.SetParameter("heightSquared", 1f);
                handle.UseShader(shader);
                handle.DrawPrimitives(DrawPrimitiveTopology.TriangleStrip, texture, beam.Strip);
            }
            handle.UseShader(null);
            handle.SetTransform(Matrix3x2.Identity);
        }, null);
    }

    private void CollectLights(MapCoordinates viewer)
    {
        _count = 0;
        var maxRange = _config.GetCVar(CVars.MaxLightRadius);
        var budget = Math.Min(32, _config.GetCVar(CVars.MaxLightCount));
        var maxDistance = (maxRange + 24f) * (maxRange + 24f);
        foreach (var face in Faces)
        {
            if (_count >= budget || Transform(face.Wall).MapID != viewer.MapId || !Partner(face, out var other))
                continue;

            var entry = GetMouth(face);
            var exit = GetMouth(other);
            if (Vector2.DistanceSquared(viewer.Position, exit.Center.Position) > maxDistance &&
                Vector2.DistanceSquared(viewer.Position, entry.Center.Position) > maxDistance)
                continue;

            var turn = entry.TurnTo(exit);
            var aperture = Box2.CenteredAround(entry.Center.Position, Vector2.One);
            _sources.Clear();
            _trees.Clear();
            _lights.GetIntersectingTrees(viewer.MapId, aperture.Enlarged(maxRange), ref _trees);
            foreach (var (uid, tree) in _trees)
            {
                var local = Xforms.GetInvWorldMatrix(uid).TransformBox(aperture);
                var sources = _sources;
                tree.Tree.QueryAabb(ref sources, static (ref List<Entity<SharedPointLightComponent, TransformComponent>> list,
                    in Robust.Shared.Physics.ComponentTreeEntry<SharedPointLightComponent> item) =>
                {
                    list.Add(item);
                    return true;
                }, local, approx: true);
            }

            var radius = 0f;
            foreach (var source in _sources)
                radius = MathF.Max(radius, source.Comp1.Radius);

            _edges.Clear();
            var ready = false;
            foreach (var source in _sources)
            {
                if (source.Comp1 is not PointLightComponent light || !light.Enabled || light.ContainerOccluded ||
                    light.Energy <= 0f || light.Radius <= 1f || light.Color == Color.Black)
                    continue;

                var (position, rotation) = Xforms.GetWorldPositionRotation(source.Comp2);
                position += rotation.RotateVec(light.Offset);
                var delta = position - entry.Center.Position;
                var range = MathF.Min(maxRange, light.Radius);
                var origin = new Vector2(-Vector2.Dot(delta, entry.Tangent), -Vector2.Dot(delta, entry.Normal));
                var side = MathF.Max(0f, MathF.Abs(origin.X) - HalfWidth);
                if (origin.Y >= -0.01f || side * side + origin.Y * origin.Y + 1f >= range * range)
                    continue;

                if (!ready)
                {
                    radius = MathF.Min(radius, maxRange);
                    CollectEdges(entry, face.Wall, -1f, radius);
                    CollectEdges(exit, other.Wall, 1f, radius);
                    ready = true;
                }

                if (_count == _projections.Count)
                    _projections.Add(new Projection());
                var beam = _projections[_count];
                if (!BuildStrip(beam, exit, origin, range))
                    continue;

                beam.Light = light;
                beam.Axis = (turn + SharedPointLightSystem.GetMaskWorldRotation(light, rotation)).RotateVec(Vector2.UnitX);
                if (++_count >= budget)
                    return;
            }
        }
    }

    // Unfold both rooms into one coordinate system. The opening spans y=0.
    private void CollectEdges(Mouth mouth, EntityUid host, float sign, float radius)
    {
        _occluders.Clear();
        var bounds = Box2.CenteredAround(mouth.Center.Position, new Vector2(2f * radius));
        _walls.QueryAabb(_occluders, mouth.Center.MapId, bounds);
        var axis = mouth.Tangent;
        foreach (var wall in _occluders)
        {
            var polygon = wall.Comp1.Polygon;
            if (wall.Owner == host || !wall.Comp1.Enabled || polygon.Length < 3)
                continue;

            var matrix = Xforms.GetWorldMatrix(wall.Comp2);
            Vector2 Local(Vector2 p)
            {
                var delta = Vector2.Transform(p, matrix) - mouth.Center.Position;
                return new Vector2(Vector2.Dot(delta, axis), Vector2.Dot(delta, mouth.Normal));
            }

            var last = Local(polygon[^1]);
            foreach (var vertex in polygon)
            {
                var a = last;
                var b = last = Local(vertex);
                if (a.Y <= 0f && b.Y <= 0f)
                    continue;
                if (a.Y < 0f)
                    a = Vector2.Lerp(a, b, a.Y / (a.Y - b.Y));
                if (b.Y < 0f)
                    b = Vector2.Lerp(b, a, b.Y / (b.Y - a.Y));
                _edges.Add((a * sign, b * sign));
            }
        }
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private bool BuildStrip(Projection beam, Mouth exit, Vector2 origin, float range)
    {
        var reach = MathF.Sqrt(range * range - 1f);
        var start = MathF.Atan2(-HalfWidth - origin.X, -origin.Y);
        var end = MathF.Atan2(HalfWidth - origin.X, -origin.Y);
        var step = (end - start) / Steps;
        if (step <= 0f)
            return false;
        for (var i = 0; i <= Steps; i++)
        {
            var (sin, cos) = MathF.SinCos(start + step * i);
            _directions[i] = new Vector2(sin, cos);
            _depths[i] = reach;
        }

        foreach (var (p, q) in _edges)
        {
            var a = p - origin;
            var b = q - origin;
            if (MathF.Max(a.Y, b.Y) <= 0f || MathF.Min(a.Y, b.Y) >= reach)
                continue;
            if (a.Y < 0f)
                a = Vector2.Lerp(a, b, a.Y / (a.Y - b.Y));
            if (b.Y < 0f)
                b = Vector2.Lerp(b, a, b.Y / (b.Y - a.Y));

            if (Cross(_directions[0], a) > 0f && Cross(_directions[0], b) > 0f ||
                Cross(_directions[Steps], a) < 0f && Cross(_directions[Steps], b) < 0f)
                continue;

            var lo = MathF.Atan2(a.X, a.Y);
            var hi = MathF.Atan2(b.X, b.Y);
            if (lo > hi)
                (lo, hi) = (hi, lo);
            if (lo > end || hi < start)
                continue;

            var first = Math.Max(0, (int) MathF.Ceiling((lo - start) / step));
            var final = Math.Min(Steps, (int) MathF.Floor((hi - start) / step));
            var edge = b - a;
            var area = Cross(a, edge);
            for (var i = first; i <= final; i++)
            {
                var d = area / Cross(_directions[i], edge);
                if (d > 0f && d < _depths[i])
                    _depths[i] = d;
            }
        }

        var visible = false;
        var source = exit.Center.Position + origin.X * exit.Tangent + origin.Y * exit.Normal;
        beam.Bounds = new Circle(source, reach);
        beam.Range = range;
        for (var i = 0; i <= Steps; i++)
        {
            var ray = _directions[i];
            var near = -origin.Y / ray.Y;
            var far = MathF.Max(near, _depths[i]);
            visible |= far > near;
            var dir = ray.X * exit.Tangent + ray.Y * exit.Normal;
            var color = i == 0 || i == Steps ? Color.Transparent : Color.White;
            beam.Strip[i * 2] = new DrawVertexUV2DColor(source + dir * near, Vector2.One * 0.5f + dir * (near / (2f * range)), color);
            beam.Strip[i * 2 + 1] = new DrawVertexUV2DColor(source + dir * far, Vector2.One * 0.5f + dir * (far / (2f * range)), color);
        }
        return visible;
    }
}
