/*
 * Ported from eris-webserv/Monolith, pzn_planet_redo (912c26b).
 * Licensed under AGPL-3.0.
 */

// Mono Start
using System.Numerics;
using Content.Client._Mono.Crocus;
using Content.Client.Graphics;
using Content.Client.Light;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared;
using Robust.Shared.Collections;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Prototypes;
using static Content.Client._CE.ZLevels.Light.CEZLightProjectionSystem;

namespace Content.Client._CE.ZLevels.Light;

internal sealed partial class CEZProjectedLightOverlay : Overlay
{
    private static ProtoId<ShaderPrototype> LightShader = "CEZProjectedLight";
    private static ProtoId<ShaderPrototype> CopyShader = "CEZLightBufferCopy";
    private static ProtoId<ShaderPrototype> CloudShader = "CEZLightCloudMask";
    private const float WallHeight = 1f;
    private const float CloudThickness = 0.25f;
    private const float MinFraction = 0.0001f;
    private static ushort[][] WallFaces = BuildWallFaces();

    // Changing these is performance expensive. If 6 isn't enough you may have an issue.
    private const int Samples = 6;
    private const float SourceRadius = 0.25f;
    private static Vector2[] SampleOffsets = BuildSampleOffsets();

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private ILightManager _lighting = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;

    private CEZLightProjectionSystem _lights;
    private CrocusCloudSystem _clouds;
    private SharedMapSystem _map;
    private SharedTransformSystem _transform;
    private OccluderSystem _occluders;
    private List<ProjectedLight> _visible = new();
    private List<Entity<MapGridComponent>> _receivers = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private List<(EntityUid Uid, OccluderTreeComponent Comp)> _wallTrees = new();
    private List<PlaneGeometry> _geometry = new();
    private int _planeCount;
    private Vector2[] _wallCorners = new Vector2[PhysicsConstants.MaxPolygonVertices * 2];
    private List<Vector2> _emitters = new(Samples);
    private List<ShaderInstance> _lightShaders = new();
    private List<ShaderInstance> _cloudShaders = new();
    private ShaderInstance? _crocusShader;
    private OverlayResourceCache<LightBuffer> _buffers = new();
    private IRenderTexture?[] _masks = new IRenderTexture?[3];

    private Action _drawMask;
    private Action _drawProjected;
    private Action _copyBack;
    private DrawingHandleWorld _world = default!;
    private DrawingHandleScreen _screen = default!;
    private ShaderInstance _copy = default!;
    private IRenderTexture _source = default!;
    private IRenderTexture _buffer = default!;
    private Matrix3x2 _worldToBuffer;
    private Box2 _bounds;
    private int _next;
    private int _budget;
    private int _softBudget;
    private ProjectedLight _light;
    private Texture _beam = default!;
    private Vector2 _emitter;
    private int _maskSize;

    public override OverlaySpace Space => OverlaySpace.BeforeLighting;

    public CEZProjectedLightOverlay(IEntityManager entities, CEZLightProjectionSystem lights)
    {
        IoCManager.InjectDependencies(this);
        _lights = lights;
        _clouds = entities.System<CrocusCloudSystem>();
        _map = entities.System<SharedMapSystem>();
        _transform = entities.System<SharedTransformSystem>();
        _occluders = entities.System<OccluderSystem>();
        _drawMask = DrawBlockers;
        _drawProjected = DrawProjected;
        _copyBack = CopyBack;
        ZIndex = AfterLightTargetOverlay.ContentZIndex + 2;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var viewport = args.Viewport;
        if (viewport.Eye is not { DrawLight: true } eye || !_lights.TryGetTarget(args.MapUid, out var targetPlane))
            return;

        _receivers.Clear();
        _map.FindGridsIntersecting(args.MapUid, args.WorldAABB, ref _receivers, approx: true, includeMap: true);
        _receivers.RemoveAll(static grid => grid.Comp.ChunkCount == 0);
        if (_receivers.Count == 0)
            return;

        var budget = Math.Min(_cfg.GetCVar(CVars.MaxLightCount), _cfg.GetCVar(CVars.MaxShadowcastingLights));
        if (budget <= 0)
            return;

        _visible.Clear();
        _lights.CollectProjected(targetPlane, args.WorldAABB, _visible);
        if (_visible.Count == 0)
            return;

        var softBudget = _cfg.GetCVar(CVars.LightSoftShadows) ? budget / Samples : 0;
        if (_visible.Count > (softBudget > 0 ? softBudget : budget))
            _visible.Sort(static (a, b) => a.DistanceSquared.CompareTo(b.DistanceSquared));

        var next = 0;
        if (TryPrepareNext(ref next, args.WorldAABB, softBudget > 0))
            RenderProjected(args, eye, next, budget, softBudget);
    }

    private void RenderProjected(in OverlayDrawArgs args, IEye eye, int next, int budget, int softBudget)
    {
        var viewport = args.Viewport;
        var target = viewport.LightRenderTarget;
        var resources = _buffers.GetForViewport(viewport, static _ => new LightBuffer());
        if (resources.Target is not { } buffer || buffer.Size != target.Size)
        {
            resources.Target?.Dispose();
            resources.Target = buffer = _clyde.CreateLightRenderTarget(target.Size, "Z-light buffer", depthStencil: false);
        }

        _world = args.WorldHandle;
        _screen = args.RenderHandle.DrawingHandleScreen;
        _source = target;
        _buffer = buffer;
        _copy = _prototypes.Index(CopyShader).Instance();
        _bounds = args.WorldAABB;
        _worldToBuffer = buffer.GetWorldToLocalMatrix(eye, viewport.RenderScale * (target.Size / (Vector2) viewport.Size));
        _next = next;
        _budget = budget;
        _softBudget = softBudget;
        _screen.RenderInRenderTarget(buffer, _drawProjected, null);
        _screen.RenderInRenderTarget(target, _copyBack, null);
    }

    private void CopyBack() => CopyLight(_buffer);

    private void CopyLight(IRenderTexture source)
    {
        _screen.UseShader(_copy);
        _screen.DrawTextureRect(source.Texture, new UIBox2(Vector2.Zero, source.Size));
        _screen.UseShader(null);
    }

    private void DrawProjected()
    {
        CopyLight(_source);
        var pass = 0;
        do
        {
            DrawLight(_worldToBuffer, pass++);
        } while (pass < _budget && TryPrepareNext(ref _next, _bounds, pass < _softBudget));
    }

    private bool TryPrepareNext(ref int next, Box2 bounds, bool soft)
    {
        while (next < _visible.Count)
        {
            _light = _visible[next++];
            if (!TargetCanReceive(bounds) || !PrepareGeometry(soft))
                continue;

            _beam = Texture.White;
            if (_light.Source.LightMask is { } maskId)
            {
                if (!_prototypes.TryIndex(maskId, out var lightMask) ||
                    !_resources.TryGetResource<TextureResource>(lightMask.MaskPath, out var resource))
                    continue;

                _beam = resource.Texture;
            }

            return true;
        }

        return false;
    }

    private bool TargetCanReceive(Box2 bounds)
    {
        var fromBelow = _light.Origin.Altitude < _light.Target.Altitude;
        var area = Box2.CenteredAround(_light.Position, new Vector2(_light.Reach * 2f)).Intersect(bounds);
        foreach (var grid in _receivers)
        {
            var inverse = _transform.GetInvWorldMatrix(grid.Owner);
            var local = inverse.TransformBox(area);
            var size = grid.Comp.TileSize;
            var cells = new Box2(local.BottomLeft / size, local.TopRight / size);
            if (fromBelow && !HasOpening(grid, cells))
                continue;

            var disk = new Circle(Vector2.Transform(_light.Position, inverse) / size, _light.Reach / size);
            var tiles = _map.GetLocalTilesIntersecting(grid.Owner, grid.Comp, cells);
            while (tiles.MoveNext(out var tile))
            {
                if (fromBelow && !CEZLevelOpeningCache.IsOpeningTile(tile.Tile, _tiles))
                    continue;

                if (disk.Intersects(new Box2(tile.GridIndices, tile.GridIndices + 1)))
                    return true;
            }
        }

        return false;
    }

    private bool HasOpening(Entity<MapGridComponent> grid, Box2 cells)
    {
        return _lights.Openings.HasOpeningInTileBounds(grid, cells.BottomLeft.Floored(), cells.TopRight.Ceiled() - 1,
            _map, _tiles);
    }

    private bool PrepareGeometry(bool soft)
    {
        _planeCount = 0;
        _emitters.Clear();
        var shadows = _light.Source.CastShadows && _lighting.DrawShadows;
        var spread = soft && shadows && _light.Source.Softness > 0f ? SourceRadius : 0f;
        var altitude = _light.EmitterAltitude;
        var fromBelow = _light.Origin.Altitude < _light.Target.Altitude;
        if (fromBelow)
            altitude = MathF.Min(altitude, _light.Target.Altitude - MinFraction);

        var span = _light.Target.Altitude - altitude;
        var low = fromBelow ? _light.Origin.Altitude : _light.Target.Altitude;
        var high = MathF.Max(altitude, _light.Target.Altitude);
        PlaneGeometry? sourceWalls = null;
        var planes = _lights.Planes;
        var first = FirstPlaneAbove(planes, low - WallHeight);
        var endPlane = FirstPlaneAbove(planes, high + CloudThickness);
        var penumbra = false;
        for (var i = 0; i < endPlane - first; i++)
        {
            var plane = planes[fromBelow ? first + i : endPlane - i - 1];
            var floor = plane.Altitude - altitude;
            var ceiling = floor + WallHeight;
            if (_planeCount == _geometry.Count)
                _geometry.Add(new PlaneGeometry());

            var geometry = _geometry[_planeCount];
            geometry.Reset(plane.Map);

            // Rays arriving from below must also clear the receiving floor.
            if (plane.Altitude > low && plane.Altitude <= high)
            {
                if (plane.Id == MapId.Nullspace)
                    return false;

                var fraction = Math.Clamp(floor / span, MinFraction, 1f);
                var radius = _light.Reach * fraction + spread * (1f - fraction);
                if (CollectFloorsAndCheckSealed(geometry, radius))
                    return false;

                geometry.FloorFraction = fraction;
            }

            if (shadows)
            {
                var start = floor / span;
                var end = ceiling / span;
                geometry.Near = MathF.Max(MathF.Min(start, end), MinFraction);
                geometry.Far = MathF.Min(MathF.Max(start, end), 1f);
                if (geometry.Near < geometry.Far)
                {
                    CollectWalls(geometry, plane.Id, _light.Reach * geometry.Far + spread);
                    if (plane.Map == _light.Origin.Map && geometry.WallCounts.Count != 0)
                    {
                        if (InsideWall(geometry, _light.Position))
                            return false;
                        sourceWalls = geometry;
                    }
                }
            }

            if (plane.Cloud)
            {
                var lower = MathF.Max(MathF.Min(0f, span), floor - CloudThickness);
                var upper = MathF.Min(MathF.Max(0f, span), floor);
                if (upper > lower)
                {
                    geometry.CloudFraction = (lower + upper) / (2f * span);
                    geometry.CloudOverlap = (upper - lower) / CloudThickness;
                }
            }

            penumbra |= geometry.WallCounts.Count != 0 || geometry.GridCount != 0 && geometry.FloorFraction < 1f;
            if (geometry.GridCount != 0 || geometry.WallCounts.Count != 0 || geometry.CloudOverlap > 0f)
                _planeCount++;
        }

        if (spread > 0f && penumbra)
        {
            foreach (var offset in SampleOffsets)
            {
                var emitter = _light.Position + offset;
                if (sourceWalls == null || !InsideWall(sourceWalls, emitter))
                    _emitters.Add(emitter);
            }
        }

        if (_emitters.Count == 0)
            _emitters.Add(_light.Position);
        return true;
    }

    private bool CollectFloorsAndCheckSealed(PlaneGeometry geometry, float radius)
    {
        var bounds = Box2.CenteredAround(_light.Position, new Vector2(radius * 2f));
        _grids.Clear();
        _map.FindGridsIntersecting(geometry.Map, bounds, ref _grids, approx: true, includeMap: true);
        foreach (var grid in _grids)
        {
            if (grid.Comp.ChunkCount == 0)
                continue;

            var size = grid.Comp.TileSize;
            var center = Vector2.Transform(_light.Position, _transform.GetInvWorldMatrix(grid.Owner)) / size;
            var disk = new Circle(center, radius / size);
            var cells = Box2.CenteredAround(center, new Vector2(2f * radius / size));
            if (!HasOpening(grid, cells))
                return true;

            var tiles = _map.GetLocalTilesIntersecting(grid.Owner, grid.Comp, cells, ignoreEmpty: false);
            var solid = true;
            FloorGrid? floor = null;
            while (tiles.MoveNext(out var tile))
            {
                var indices = tile.GridIndices;
                if (!disk.Intersects(new Box2(indices, indices + 1)))
                    continue;

                if (CEZLevelOpeningCache.IsOpeningTile(tile.Tile, _tiles))
                {
                    solid = false;
                    continue;
                }

                floor ??= geometry.NextGrid(_transform.GetWorldMatrix(grid.Owner));
                floor.Tiles.Add(new WorldRect(new Box2(indices * size, (indices + 1) * size), Color.Black));
            }

            if (solid && floor != null)
                return true;
        }

        return false;
    }

    private void CollectWalls(PlaneGeometry geometry, MapId map, float radius)
    {
        var bounds = Box2.CenteredAround(_light.Position, new Vector2(2f * radius));
        _wallTrees.Clear();
        _occluders.GetIntersectingTrees(map, bounds, ref _wallTrees);
        var state = (Geometry: geometry, Transform: _transform);
        foreach (var (uid, tree) in _wallTrees)
        {
            if (tree.Tree.Count == 0)
                continue;

            var local = _transform.GetInvWorldMatrix(uid).TransformBox(bounds);
            tree.Tree.QueryAabb(ref state, CollectWall, local, approx: true);
        }
    }

    private static bool CollectWall(ref (PlaneGeometry Geometry, SharedTransformSystem Transform) state,
        in ComponentTreeEntry<OccluderComponent> wall)
    {
        var polygon = wall.Component.Polygon;
        if (!wall.Component.Enabled || polygon.Length < 3 || polygon.Length > PhysicsConstants.MaxPolygonVertices)
            return true;

        var matrix = state.Transform.GetWorldMatrix(wall.Transform);
        foreach (var point in polygon)
            state.Geometry.WallVertices.Add(Vector2.Transform(point, matrix));
        state.Geometry.WallCounts.Add(polygon.Length);
        return true;
    }

    // lower bound on altitude-sorted planes
    private static int FirstPlaneAbove(IReadOnlyList<LightPlane> planes, float altitude)
    {
        int lo = 0, hi = planes.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (planes[mid].Altitude <= altitude)
                lo = mid + 1;
            else
                hi = mid;
        }

        return lo;
    }

    private void DrawLight(Matrix3x2 worldToBuffer, int pass)
    {
        var source = _light.Source;
        IRenderTexture? mask = null;
        if (_planeCount != 0)
        {
            var diameter = 2f * _light.Reach * Vector2.TransformNormal(Vector2.UnitX, worldToBuffer).Length();
            var slot = diameter <= 128f ? 0 : diameter <= 256f ? 1 : 2;
            _maskSize = 128 << slot;
            mask = _masks[slot] ??= _clyde.CreateRenderTarget(new Vector2i(_maskSize, _maskSize),
                RenderTargetColorFormat.Rgba8, new TextureSampleParameters { Filter = true }, "Z-light aperture");
        }

        if (pass == _lightShaders.Count)
            _lightShaders.Add(_prototypes.Index(LightShader).InstanceUnique());

        var shader = _lightShaders[pass];
        var rotation = SharedPointLightSystem.GetMaskWorldRotation(source, _light.Rotation);
        shader.SetParameter("aperture", mask?.Texture ?? Texture.White);
        shader.SetParameter("beamAxis", rotation.RotateVec(Vector2.UnitX));
        shader.SetParameter("lightColor", source.Color);
        shader.SetParameter("lightRange", _light.Range);
        shader.SetParameter("lightPower", source.Energy / _emitters.Count);
        shader.SetParameter("lightFalloff", source.Falloff);
        shader.SetParameter("lightCurveFactor", source.CurveFactor);
        shader.SetParameter("projectedRadius", _light.Reach);
        shader.SetParameter("heightSquared", _light.HeightSquared);

        var offset = new Vector2(_light.Reach);
        var bounds = new Box2(_light.Position - offset, _light.Position + offset);
        foreach (var emitter in _emitters)
        {
            if (mask != null)
            {
                _emitter = emitter;
                _world.RenderInRenderTarget(mask, _drawMask, Color.White);
            }

            _world.SetTransform(worldToBuffer);
            _world.UseShader(shader);
            _world.DrawTextureRect(_beam, bounds);
            _world.UseShader(null);
        }
    }

    private void DrawBlockers()
    {
        var scale = new Vector2(1f, -1f) * (_maskSize / (2f * _light.Reach));
        var center = new Vector2(_maskSize / 2f) + (_emitter - _light.Position) * scale;
        var cloudPass = 0;
        for (var i = 0; i < _planeCount; i++)
        {
            var geometry = _geometry[i];
            if (geometry.GridCount != 0)
            {
                var matrix = Matrix3x2.CreateTranslation(-_emitter) *
                             Matrix3x2.CreateScale(scale / geometry.FloorFraction) *
                             Matrix3x2.CreateTranslation(center);
                for (var j = 0; j < geometry.GridCount; j++)
                {
                    var grid = geometry.Grids[j];
                    _world.SetTransform(grid.World * matrix);
                    _world.DrawRects(grid.Tiles.Span);
                }
            }

            if (geometry.WallCounts.Count != 0)
                DrawWallBlockers(geometry, scale, center);

            if (geometry.CloudOverlap > 0f)
                DrawCloudMask(geometry, ref cloudPass);
        }
    }

    private void DrawWallBlockers(PlaneGeometry geometry, Vector2 scale, Vector2 center)
    {
        var corners = _wallCorners;
        _world.SetTransform(Matrix3x2.Identity);
        var vertex = 0;
        foreach (var count in geometry.WallCounts)
        {
            for (var i = 0; i < count; i++)
            {
                var delta = (geometry.WallVertices[vertex + i] - _emitter) * scale;
                corners[i] = center + delta / geometry.Near;
                corners[i + count] = center + delta / geometry.Far;
            }

            vertex += count;
            _world.DrawPrimitives(DrawPrimitiveTopology.TriangleList, WallFaces[count], corners.AsSpan(0, count * 2), Color.Black);
        }
    }

    private void DrawCloudMask(PlaneGeometry geometry, ref int pass)
    {
        var center = Vector2.Lerp(_emitter, _light.Position, geometry.CloudFraction);
        var radius = _light.Reach * geometry.CloudFraction;
        var scale = _maskSize / (2f * radius);
        var worldToMask = Matrix3x2.CreateTranslation(-center) * Matrix3x2.CreateScale(scale, -scale) *
                          Matrix3x2.CreateTranslation(_maskSize / 2f, _maskSize / 2f);
        var shader = _crocusShader ??= _prototypes.Index(CrocusCloudSystem.CloudShader).InstanceUnique();
        if (!_clouds.TryConfigureLightMask(shader, geometry.Map, worldToMask, geometry.CloudOverlap))
        {
            // Each queued layer needs its own uniforms until this mask is flushed.
            if (pass == _cloudShaders.Count)
                _cloudShaders.Add(_prototypes.Index(CloudShader).InstanceUnique());
            shader = _cloudShaders[pass++];
            shader.SetParameter("cloudCenter", center);
            shader.SetParameter("cloudReach", radius);
            shader.SetParameter("cloudOverlap", geometry.CloudOverlap);
        }

        _world.SetTransform(Matrix3x2.Identity);
        _world.UseShader(shader);
        _world.DrawRect(new Box2(0, 0, _maskSize, _maskSize), Color.White);
        _world.UseShader(null);
    }

    private static ushort[][] BuildWallFaces()
    {
        var faces = new ushort[PhysicsConstants.MaxPolygonVertices + 1][];
        for (var n = 3; n < faces.Length; n++)
        {
            var list = new List<ushort>((n - 2) * 6 + n * 6);
            for (var i = 1; i < n - 1; i++)
            {
                list.AddRange([0, (ushort) i, (ushort) (i + 1)]);
                list.AddRange([(ushort) n, (ushort) (n + i + 1), (ushort) (n + i)]);
            }

            for (var i = 0; i < n; i++)
            {
                var j = (i + 1) % n;
                list.AddRange([(ushort) i, (ushort) (n + i), (ushort) (n + j)]);
                list.AddRange([(ushort) i, (ushort) (n + j), (ushort) j]);
            }

            faces[n] = list.ToArray();
        }

        return faces;
    }

    private static Vector2[] BuildSampleOffsets()
    {
        var offsets = new Vector2[Samples];
        for (var i = 0; i < Samples; i++)
        {
            var angle = i * 2.3999632f;
            var radius = SourceRadius * MathF.Sqrt((i + 0.5f) / Samples);
            offsets[i] = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
        }

        return offsets;
    }

    private static bool InsideWall(PlaneGeometry geometry, Vector2 point)
    {
        var vertex = 0;
        foreach (var count in geometry.WallCounts)
        {
            var inside = false;
            for (int i = 0, j = count - 1; i < count; j = i++)
            {
                var a = geometry.WallVertices[vertex + i];
                var b = geometry.WallVertices[vertex + j];
                if ((a.Y > point.Y) != (b.Y > point.Y) && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }

            if (inside)
                return true;
            vertex += count;
        }

        return false;
    }

    protected override void DisposeBehavior()
    {
        _buffers.Dispose();
        foreach (var mask in _masks)
            mask?.Dispose();
        foreach (var shader in _lightShaders)
            shader.Dispose();
        foreach (var shader in _cloudShaders)
            shader.Dispose();
        _crocusShader?.Dispose();
        base.DisposeBehavior();
    }

    private sealed class LightBuffer : IDisposable
    {
        public IRenderTexture? Target;

        public void Dispose() => Target?.Dispose();
    }

    private sealed class PlaneGeometry
    {
        public EntityUid Map;
        public float FloorFraction;
        public float Near;
        public float Far;
        public float CloudFraction;
        public float CloudOverlap;
        public List<FloorGrid> Grids = new();
        public int GridCount;
        public List<Vector2> WallVertices = new();
        public List<int> WallCounts = new();

        public FloorGrid NextGrid(Matrix3x2 world)
        {
            if (GridCount == Grids.Count)
                Grids.Add(new FloorGrid());

            var grid = Grids[GridCount++];
            grid.World = world;
            grid.Tiles.Clear();
            return grid;
        }

        public void Reset(EntityUid map)
        {
            Map = map;
            GridCount = 0;
            CloudOverlap = 0f;
            WallVertices.Clear();
            WallCounts.Clear();
        }
    }

    private sealed class FloorGrid
    {
        public Matrix3x2 World;
        public ValueList<WorldRect> Tiles = new();
    }
}
// Mono End
