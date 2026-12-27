using System.Numerics;
using Content.Shared._Mono.Engineering;
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Content.Shared.Maps;
using Content.Shared.RCD;
using Content.Shared.RCD.Systems;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Engineering;

public sealed partial class WorkPlanOverlaySystem
{
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private SharedShipRepairSystem _repair = default!;
    [Dependency] private ITileDefinitionManager _tileDefs = default!;
    [Dependency] private SharedAtmosPipeLayersSystem _layers = default!;
    [Dependency] private IGameTiming _clock = default!;

    private sealed class PlanDetails(WorkPlanOverlaySystem system, IResourceCache resources) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.ScreenSpace;
        private Font _font = new VectorFont(resources.GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 10);
        private Font _gauge = new VectorFont(resources.GetResource<FontResource>("/Fonts/_Mono/ChakraPetch/ChakraPetch-SemiBold.ttf"), 12);
        private Dictionary<int, (string Text, Vector2 Size)> _lengths = new();
        private Color _phosphor = Color.FromHex("#86FF95");
        private List<(string Text, Color Color)> _lines = new();
        private List<EntProtoId> _objects = new();
        private List<string> _parts = new();
        private Vector2i _tile;
        private List<Vector2i>? _tiles;
        private int _queued;
        private ulong _completed;
        private TimeSpan _refresh;
        private float _width;
        private Color _background = Color.FromHex("#11161AF0");
        private Color _saved = Color.FromHex("#CEACFF");
        private Color _active = Color.FromHex("#75FFD4");

        protected override void Draw(in OverlayDrawArgs args)
        {
            if (args.ViewportControl is not { } viewport || system._player.LocalEntity is not { } user ||
                !system.TryComp<WorkPlanComponent>(user, out var plan) || plan.Grid is not { } grid ||
                !system.TryComp<MapGridComponent>(grid, out var map) || system.Transform(grid).MapID != args.MapId ||
                !system.TryComp<WorkPlannerComponent>(plan.Tool, out var tool))
                return;
            if (!plan.Ready && system._dimensions is { } draft && draft.Grid == grid)
            {
                var transform = system._transform.GetWorldMatrix(grid) * viewport.GetWorldToScreenMatrix();
                var center = Vector2.Transform(draft.Bounds.Center, transform);
                var side = draft.Side * draft.Bounds.Size * 0.5f;
                DrawLength(args, center, Vector2.TransformNormal(new Vector2(0, side.Y), transform), (int) draft.Bounds.Width);
                DrawLength(args, center, Vector2.TransformNormal(new Vector2(side.X, 0), transform), (int) draft.Bounds.Height);
            }
            system.TryComp<WorkQueueComponent>(user, out var queue);
            if (!plan.Ready && queue == null)
                return;
            var mouse = system._eye.ScreenToMap(system._input.MouseScreenPosition);
            if (mouse.MapId != args.MapId)
                return;
            var tile = system._map.WorldToTile(grid, map, mouse.Position);
            var handle = args.ScreenHandle;
            var count = queue?.Batches.Count ?? 0;
            if (_tiles != plan.Tiles || tile != _tile || _queued != count || _completed != plan.Completed ||
                plan.Recipe == null && system._clock.CurTime >= _refresh)
            {
                _tiles = plan.Tiles;
                _tile = tile;
                _queued = count;
                _completed = plan.Completed;
                _refresh = system._clock.CurTime + TimeSpan.FromSeconds(0.5);
                _lines.Clear();
                if (plan.Executing)
                    AddCurrent(plan, tool, grid);
                if (queue != null)
                {
                    foreach (var batch in queue.Batches)
                        Add(plan.Tool, tool, grid, batch.Tiles, batch.Recipe, batch.Direction, batch.Layer, batch.Covered, _saved);
                }
                if (!plan.Executing && plan.Ready)
                    AddCurrent(plan, tool, grid);
                _width = 0;
                foreach (var line in _lines)
                    _width = Math.Max(_width, handle.GetDimensions(_font, line.Text, 1f).X);
            }
            if (_lines.Count == 0)
                return;
            var height = _font.GetLineHeight(1f);
            var size = new Vector2(_width + 16, _lines.Count * height + 10);
            var cursor = viewport.WorldToScreen(mouse.Position);
            var pos = cursor + new Vector2(20, 20);
            if (pos.X + size.X > args.ViewportBounds.Right)
                pos.X = cursor.X - size.X - 12;
            if (pos.Y + size.Y > args.ViewportBounds.Bottom)
                pos.Y = cursor.Y - size.Y - 12;
            pos = Vector2.Max(pos, (Vector2) args.ViewportBounds.TopLeft);
            handle.DrawRect(new UIBox2(pos, pos + size), _background);
            pos += new Vector2(8, 5);
            foreach (var line in _lines)
            {
                handle.DrawString(_font, pos, line.Text, line.Color);
                pos.Y += height;
            }
        }

        private void DrawLength(in OverlayDrawArgs args, Vector2 center, Vector2 offset, int length)
        {
            if (offset.LengthSquared() < 1f)
                return;
            var handle = args.ScreenHandle;
            if (!_lengths.TryGetValue(length, out var label))
            {
                var text = system.Loc.GetString("mmc-plan-length", ("length", length));
                label = (text, handle.GetDimensions(_gauge, text, 1f));
                _lengths.Add(length, label);
            }
            var normal = Vector2.Normalize(offset);
            var margin = 9f + Vector2.Dot(Vector2.Abs(normal), label.Size) * 0.5f;
            var delta = offset + normal * margin;
            var pos = center + delta - label.Size * 0.5f;
            var lower = (Vector2) args.ViewportBounds.TopLeft;
            var upper = (Vector2) args.ViewportBounds.BottomRight - label.Size;
            if (pos.X < lower.X || pos.Y < lower.Y || pos.X > upper.X || pos.Y > upper.Y)
                pos = center - delta - label.Size * 0.5f;
            pos = Vector2.Clamp(pos, lower, Vector2.Max(lower, upper));
            handle.DrawString(_gauge, pos + Vector2.One, label.Text, Color.Black);
            handle.DrawString(_gauge, pos, label.Text, _phosphor);
        }

        private void AddCurrent(WorkPlanComponent plan, WorkPlannerComponent tool, EntityUid grid)
        {
            var index = plan.Tiles.IndexOf(_tile);
            if (index >= 0 && !plan.IsComplete(index))
                Add(plan.Tool, tool, grid, plan.Tiles, plan.Recipe, plan.Direction, plan.Layer, plan.Covered, _active);
        }

        private void Add(EntityUid uid, WorkPlannerComponent tool, EntityUid grid, List<Vector2i> tiles,
            ProtoId<RCDPrototype>? recipe, Direction direction, AtmosPipeLayer? layer, ulong covered, Color color)
        {
            var index = tiles.IndexOf(_tile);
            if (index < 0)
                return;
            if (recipe == null)
            {
                AddRepair(uid, grid, color);
                return;
            }
            var pipes = tool.Straight != null;
            if (pipes)
                recipe = RCDSystem.RouteDirection(tiles, index, out direction) ? tool.Bend : tool.Straight;
            if (recipe is not { } id || !system._prototypes.TryIndex(id, out var proto))
                return;
            var name = proto.Mode == RcdMode.ConstructObject && proto.Prototype != null &&
                system._prototypes.TryIndex<EntityPrototype>(proto.Prototype, out var entity)
                ? entity.Name : system.Loc.GetString(proto.SetName);
            if (proto.Mode == RcdMode.ConstructObject && proto.Rotation != RcdRotation.Fixed)
                name = system.Loc.GetString("mmc-hover-rotation", ("name", name), ("angle", (int) Math.Round(direction.ToAngle().Degrees)));
            if (pipes)
            {
                var level = layer is { } value ? system._layers.GetPipeLayerName(value) : system.Loc.GetString("rpd-pipe-layer-free");
                name = system.Loc.GetString("mmc-hover-layer", ("name", name), ("layer", level));
            }
            var text = (covered & (1UL << index)) != 0
                ? system.Loc.GetString("mmc-hover-covered", ("name", name))
                : system.Loc.GetString("mmc-hover-cost", ("name", name), ("cost", proto.Cost));
            _lines.Add((text, color));
        }

        private void AddRepair(EntityUid uid, EntityUid grid, Color color)
        {
            if (!system.TryComp<ShipRepairToolComponent>(uid, out var srd))
                return;
            _objects.Clear();
            _parts.Clear();
            var cost = system._repair.EstimateRepair((uid, srd), grid, _tile, out _, out _, out var floor, _objects);
            if (floor is { } tile && system._tileDefs.TryGetDefinition(tile, out var def) && def is ContentTileDefinition tileDef)
                _parts.Add(system.Loc.GetString(tileDef.Name));
            foreach (var id in _objects)
            {
                if (system._prototypes.TryIndex(id, out var proto))
                    _parts.Add(proto.Name);
            }
            if (_parts.Count == 0)
            {
                _lines.Add((system.Loc.GetString(cost < 0 ? "mmc-hover-unavailable" : "mmc-hover-intact"), color));
                return;
            }
            _lines.Add((system.Loc.GetString("mmc-hover-cost", ("name", string.Join(", ", _parts)), ("cost", cost)), color));
        }
    }
}
