using System.Numerics;
using Content.Shared._Mono.Engineering;
using Content.Shared._Mono.NaniteOverlay;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Engineering;

public sealed partial class WorkPlanOverlaySystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private WorkPlanSystem _plans = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private (EntityUid Grid, Box2 Bounds, Vector2 Side)? _dimensions;

    public override void Initialize()
    {
        _overlays.AddOverlay(new PlanOverlay(this));
        _overlays.AddOverlay(new PlanDetails(this, _resources));
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay<PlanOverlay>();
        _overlays.RemoveOverlay<PlanDetails>();
    }

    private sealed class PlanOverlay(WorkPlanOverlaySystem system) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.WorldSpace;
        private static ProtoId<ShaderPrototype> ShaderId = "MieyoWorkPlan";
        private ShaderInstance? _shader;
        private ShaderInstance Shader => _shader ??= system._prototypes.Index(ShaderId).Instance();
        private ShaderInstance? _draftShader;
        private ShaderInstance? _coatingShader;
        private List<Vector2i> _preview = new();
        private Color _queued = Color.FromHex("#AE93FF");
        private Color _draft = Color.FromHex("#46FF79");
        private Color _ready = Color.FromHex("#51FF87");
        private Color _anchor = Color.FromHex("#FFCA58");
        private Color _coating = Color.FromHex("#6DE7F57A");
        private Color _invalid = Color.FromHex("#FF6652");

        protected override void Draw(in OverlayDrawArgs args)
        {
            system._dimensions = null;
            if (system._player.LocalEntity is not { } user || system.Transform(user).MapID != args.MapId)
                return;
            if (system.TryComp<NaniteOverlayEyeComponent>(user, out var eye))
                DrawCoatings(args.WorldHandle, user, eye.Range);
            if (!system.TryComp<WorkPlanComponent>(user, out var plan) ||
                !system.TryComp<WorkPlannerComponent>(plan.Tool, out var tool))
                return;

            var tiles = plan.Tiles;
            var gridId = plan.Grid;
            Vector2i? invalid = null;
            if (!plan.Ready && !plan.Executing)
            {
                var mouse = system._eye.ScreenToMap(system._input.MouseScreenPosition);
                if (mouse.MapId == args.MapId && system._plans.ResolveTile(user, plan, tool,
                        system._transform.ToCoordinates(mouse), out var hovered, out var end) &&
                    (gridId == null || gridId == hovered))
                {
                    gridId = hovered;
                    var start = tiles.Count == 0 ? end : tiles[0];
                    if (WorkPlanSystem.Trace(start, end, plan.Pattern, tool.MaxTiles, _preview) is { } trace)
                        tiles = trace;
                    else
                        invalid = end;
                }
            }
            if (gridId is not { } grid || !system.TryComp<MapGridComponent>(grid, out var map) ||
                system.Transform(grid).MapID != args.MapId)
                return;
            var handle = args.WorldHandle;
            handle.SetTransform(system._transform.GetWorldMatrix(grid));
            handle.UseShader(Shader);
            if (system.TryComp<WorkQueueComponent>(user, out var queue))
            {
                foreach (var batch in queue.Batches)
                {
                    foreach (var cell in batch.Tiles)
                    {
                        var pos = system._map.GridTileToLocal(grid, map, cell).Position;
                        handle.DrawRect(Box2.CenteredAround(pos, new Vector2(0.90f)), _queued);
                    }
                }
            }
            if (!plan.Ready && !plan.Executing && plan.Tiles.Count > 0 && invalid == null)
                DrawDraft(handle, grid, map, tiles, plan.Pattern);
            else
            {
                for (var i = 0; i < tiles.Count; i++)
                {
                    if (plan.IsComplete(i))
                        continue;
                    var center = system._map.GridTileToLocal(grid, map, tiles[i]).Position;
                    var color = i == plan.Index && (plan.Executing || !plan.Ready && plan.Tiles.Count != 0)
                        ? _anchor : plan.Ready ? _ready : _draft;
                    handle.DrawRect(Box2.CenteredAround(center, new Vector2(1.14f)), color);
                }
            }
            if (invalid is { } tile)
            {
                var center = system._map.GridTileToLocal(grid, map, tile).Position;
                handle.DrawRect(Box2.CenteredAround(center, new Vector2(1.14f)), _invalid);
            }
            handle.UseShader(null);
            handle.SetTransform(Matrix3x2.Identity);
        }

        private void DrawDraft(DrawingHandleWorld handle, EntityUid grid, MapGridComponent map, List<Vector2i> tiles, WorkPattern pattern)
        {
            var start = (Vector2) tiles[0];
            var min = start;
            var max = start;
            foreach (var tile in tiles)
            {
                min = Vector2.Min(min, tile);
                max = Vector2.Max(max, tile);
            }
            var size = max - min + Vector2.One;
            var bounds = new Box2(min * map.TileSize, (max + Vector2.One) * map.TileSize);
            var dir = new Vector2(start.X == min.X ? 1 : -1, start.Y == max.Y ? -1 : 1);
            var turn = pattern switch
            {
                WorkPattern.HorizontalFirst => 1f,
                WorkPattern.VerticalFirst => -1f,
                _ => 0f,
            };
            if (size.X == 1 || size.Y == 1)
                turn = 0;
            var side = new Vector2(turn > 0 ? dir.X : -dir.X, turn < 0 ? dir.Y : -dir.Y);
            system._dimensions = (grid, bounds, side);
            if (_draftShader == null)
            {
                _draftShader = Shader.Duplicate();
                _draftShader.SetParameter("style", 1);
            }
            _draftShader.SetParameter("footprint", new Vector4(size, dir.X, dir.Y));
            _draftShader.SetParameter("turn", turn);
            handle.UseShader(_draftShader);
            handle.DrawRect(bounds.Enlarged(0.18f * map.TileSize), _draft);
        }

        protected override void DisposeBehavior()
        {
            _draftShader?.Dispose();
            _coatingShader?.Dispose();
        }

        private void DrawCoatings(DrawingHandleWorld handle, EntityUid user, int range)
        {
            var here = system._transform.GetMapCoordinates(user);
            var drawing = false;
            var query = system.EntityQueryEnumerator<NaniteCoatingComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out _, out var transform))
            {
                var pos = system._transform.GetMapCoordinates(uid, transform);
                if (pos.MapId != here.MapId || Vector2.DistanceSquared(here.Position, pos.Position) > range * range)
                    continue;
                if (!drawing)
                {
                    if (_coatingShader == null)
                    {
                        _coatingShader = Shader.Duplicate();
                        _coatingShader.SetParameter("style", 2);
                    }
                    handle.UseShader(_coatingShader);
                    drawing = true;
                }
                handle.SetTransform(system._transform.GetWorldMatrix(uid));
                handle.DrawRect(Box2.CenteredAround(Vector2.Zero, new Vector2(1.04f)), _coating);
            }
            if (drawing)
            {
                handle.UseShader(null);
                handle.SetTransform(Matrix3x2.Identity);
            }
        }
    }
}
