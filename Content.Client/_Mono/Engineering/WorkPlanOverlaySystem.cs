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
        private List<Vector2i> _preview = new();
        private Color _queued = Color.FromHex("#BAADDE");
        private Color _draft = Color.FromHex("#91DBC8");
        private Color _ready = Color.FromHex("#70F593");
        private Color _anchor = Color.FromHex("#FFCD76");
        private Color _coating = Color.FromHex("#6DE7F5");
        private Color _invalid = Color.FromHex("#FF6652");

        protected override void Draw(in OverlayDrawArgs args)
        {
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
            for (var i = 0; i < tiles.Count; i++)
            {
                if (plan.IsComplete(i))
                    continue;
                var center = system._map.GridTileToLocal(grid, map, tiles[i]).Position;
                var color = i == plan.Index && (plan.Executing || !plan.Ready && plan.Tiles.Count != 0)
                    ? _anchor : plan.Ready ? _ready : _draft;
                handle.DrawRect(Box2.CenteredAround(center, new Vector2(1.14f)), color);
            }
            if (invalid is { } tile)
            {
                var center = system._map.GridTileToLocal(grid, map, tile).Position;
                handle.DrawRect(Box2.CenteredAround(center, new Vector2(1.14f)), _invalid);
            }
            handle.UseShader(null);
            handle.SetTransform(Matrix3x2.Identity);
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
                    handle.UseShader(Shader);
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
