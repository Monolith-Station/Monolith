using System.Numerics;
using System.Runtime.InteropServices;
using Content.Shared._Mono.Crocus;
using Content.Shared.Pinpointer;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client._Mono.Crocus;

public sealed partial class CrocusTacticalMapControl : Control
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private IResourceCache _resources = default!;

    public static Color UserColor { get; } = Color.FromHex("#64f3fc");
    public static Color RelayColor { get; } = Color.FromHex("#ffbe40");
    public Vector2 User;
    public CrocusMapObjectiveComponent? Objective;

    private Color _background = Color.FromHex("#101713");
    private Color _floor = Color.FromHex("#585749");
    private Color _wall = Color.FromHex("#b5baa4");
    private Color _door = Color.FromHex("#82bc79");
    private Color _water = Color.FromHex("#17485b");
    private CrocusTacticalMapPrototype _chart = default!;
    private Dictionary<int, Color> _terrain = new();
    private List<(Vector2 Position, string Name)> _landmarks = new();
    private List<DrawVertexUV2DColor> _surface = new();
    private Font _font;
    private Texture _circle;
    private Texture _diamond;
    private Texture _up;
    private Texture _down;
    private Box2i _bounds;
    private int _here;
    private int? _depth;
    private Dictionary<int, string> _offsets = new();
    private Vector2 _center;
    private float _zoom = 1;
    private Vector2? _drag;
    private Vector2 _panStart;

    private float Scale => MathF.Min(PixelSize.X / (float) _bounds.Width, PixelSize.Y / (float) _bounds.Height) * _zoom;
    private Vector2 Midpoint => PixelSize / 2f;

    public CrocusTacticalMapControl()
    {
        IoCManager.InjectDependencies(this);
        MouseFilter = MouseFilterMode.Stop;
        RectClipContent = true;
        _font = new VectorFont(_resources.GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Bold.ttf"), 10);
        _circle = _resources.GetResource<TextureResource>("/Textures/Interface/NavMap/beveled_circle.png").Texture;
        _diamond = _resources.GetResource<TextureResource>("/Textures/Interface/NavMap/beveled_diamond.png").Texture;
        _up = _resources.GetResource<TextureResource>("/Textures/Interface/NavMap/beveled_arrow_north.png").Texture;
        _down = _resources.GetResource<TextureResource>("/Textures/Interface/NavMap/beveled_arrow_south.png").Texture;
    }

    public void SetMap(CrocusTacticalMapPrototype map, int here)
    {
        _chart = map;
        _here = here;
        _bounds = map.Bounds;
        foreach (var (tile, color) in map.Terrain)
            _terrain[_tiles[tile.Id].TileId] = color;
        foreach (var (name, point) in map.Landmarks)
            _landmarks.Add((point, Loc.GetString(name)));
        Recenter();
    }

    public bool SetLevel(EntityUid map, int depth)
    {
        if (depth == _depth)
            return true;
        if (!_entities.TryGetComponent<MapGridComponent>(map, out var grid) ||
            !_entities.TryGetComponent<NavMapComponent>(map, out var nav))
            return false;

        _depth = depth;
        _surface.Clear();
        var water = _chart.Water.TryGetValue(depth, out var tileId) ? _tiles[tileId.Id].TileId : -1;
        var maps = _entities.System<SharedMapSystem>();
        for (var y = _bounds.Bottom; y < _bounds.Top; y++)
        {
            var start = _bounds.Left;
            var color = Color.Transparent;
            for (var x = start; x <= _bounds.Right; x++)
            {
                var next = x == _bounds.Right ? Color.Transparent : TileColor(new Vector2i(x, y));
                if (color == next)
                    continue;

                if (color != Color.Transparent)
                    AddStrip(start, x, y, color);
                color = next;
                start = x;
            }
        }
        return true;

        Color TileColor(Vector2i position)
        {
            const int size = SharedNavMapSystem.ChunkSize;
            var origin = SharedMapSystem.GetChunkIndices(position, size);
            if (!nav.Chunks.TryGetValue(origin, out var chunk))
                return Color.Transparent;

            var data = chunk.TileData[SharedNavMapSystem.GetTileIndex(position - origin * size)];
            if ((data & SharedNavMapSystem.AirlockMask) != 0)
                return _door;
            if ((data & SharedNavMapSystem.WallMask) != 0)
                return _wall;
            if ((data & SharedNavMapSystem.FloorMask) == 0)
                return Color.Transparent;

            var tile = maps.GetTileRef(map, grid, position).Tile;
            return tile.TypeId == water ? _water : _terrain.GetValueOrDefault(tile.TypeId, _floor);
        }
    }

    private void AddStrip(int start, int end, int y, Color color)
    {
        var a = new DrawVertexUV2DColor(new Vector2(start, y), color);
        var b = new DrawVertexUV2DColor(new Vector2(end, y + 1), color);
        _surface.Add(a);
        _surface.Add(new DrawVertexUV2DColor(new Vector2(end, y), color));
        _surface.Add(b);
        _surface.Add(b);
        _surface.Add(new DrawVertexUV2DColor(new Vector2(start, y + 1), color));
        _surface.Add(a);
    }

    public void Recenter()
    {
        _zoom = 1;
        _center = _bounds.Center;
    }

    public void FocusOn(Vector2 point)
    {
        _zoom = MathF.Max(_zoom, 3f);
        _center = point;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        handle.DrawRect(PixelSizeBox, _background);
        if (_depth is not { } depth || Scale <= 0)
            return;

        var limit = Vector2.Max(Vector2.Zero, _bounds.Size / 2f - Midpoint / Scale);
        _center = Vector2.Clamp(_center, _bounds.Center - limit, _bounds.Center + limit);
        var view = Matrix3x2.CreateTranslation(-_center) * Matrix3x2.CreateScale(Scale, -Scale) *
                   Matrix3x2.CreateTranslation(Midpoint);
        var previous = handle.GetTransform();
        handle.SetTransform(view * previous);
        var vertices = CollectionsMarshal.AsSpan(_surface);
        const int batch = 3072;
        for (var i = 0; i < vertices.Length; i += batch)
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White,
                vertices.Slice(i, Math.Min(batch, vertices.Length - i)));
        handle.SetTransform(previous);

        if (_zoom >= 2)
        {
            DrawStairs(handle, view, depth, _up);
            DrawStairs(handle, view, depth - 1, _down);
        }

        var user = Vector2.Transform(User, view);
        var target = Objective == null ? (Vector2?) null : Vector2.Transform(Objective.Position, view);
        if (depth == 0)
        {
            foreach (var (point, name) in _landmarks)
            {
                var half = handle.GetDimensions(_font, name, UIScale) / 2;
                var center = Vector2.Transform(point, view);
                if (target is { } relay)
                    AvoidMarker(ref center, half, relay);
                AvoidMarker(ref center, half, user);
                handle.DrawString(_font, center - half, name, UIScale, Color.White, TextOutline.Default);
            }
        }

        if (target is { } position && Objective != null)
            DrawMarker(handle, position, _diamond, RelayColor, 13, Objective.Level);
        DrawMarker(handle, user, _circle, UserColor, 8, _here);
    }

    private void AvoidMarker(ref Vector2 center, Vector2 half, Vector2 marker)
    {
        var distance = Vector2.Abs(center - marker);
        if (distance.X < half.X + 22 * UIScale && distance.Y < half.Y + 14 * UIScale)
            center.Y = marker.Y + half.Y + 14 * UIScale;
    }

    private void DrawStairs(DrawingHandleScreen handle, Matrix3x2 view, int level, Texture arrow)
    {
        if (!_chart.Stairs.TryGetValue(level, out var stairs))
            return;

        foreach (var stair in stairs)
            DrawIcon(handle, Vector2.Transform(stair, view), arrow, Color.White, 6);
    }

    private void DrawIcon(DrawingHandleScreen handle, Vector2 position, Texture icon, Color color, int radius)
    {
        var size = new Vector2(radius * UIScale);
        var outline = size + new Vector2(1.5f * UIScale);
        handle.DrawTextureRect(icon, new UIBox2(position - outline, position + outline), Color.Black);
        handle.DrawTextureRect(icon, new UIBox2(position - size, position + size), color);
    }

    private void DrawMarker(DrawingHandleScreen handle, Vector2 position, Texture icon, Color color, int radius, int depth)
    {
        DrawIcon(handle, position, icon, color, radius);
        if (_depth is not { } shown || depth == shown)
            return;

        var difference = depth - shown;
        if (!_offsets.TryGetValue(difference, out var label))
            _offsets[difference] = label = difference.ToString("+0;-0");
        var offset = new Vector2(radius + 1, -radius) * UIScale;
        handle.DrawString(_font, position + offset, label, UIScale, color, TextOutline.Default);
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick || args.Handled)
            return;
        _drag = args.RelativePixelPosition;
        _panStart = _center;
        args.Handle();
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function == EngineKeyFunctions.UIClick)
            _drag = null;
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (_drag is { } start && Scale > 0)
            _center = _panStart - (args.RelativePixelPosition - start) / new Vector2(Scale, -Scale);
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);
        if (_drag != null || Scale <= 0)
            return;

        var offset = (args.RelativePixelPosition - Midpoint) / new Vector2(Scale, -Scale);
        var zoom = Math.Clamp(_zoom * MathF.Pow(1.2f, args.Delta.Y), 1f, 10f);
        _center += offset * (1 - _zoom / zoom);
        _zoom = zoom;
        if (_zoom == 1)
            Recenter();
        args.Handle();
    }
}
