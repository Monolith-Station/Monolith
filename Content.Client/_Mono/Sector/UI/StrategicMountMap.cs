using System.Numerics;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.Sector.UI;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Input;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Sector.UI;

public sealed partial class StrategicMountMap : Control
{
    [Dependency] private IPrototypeManager _protos = default!;
    [Dependency] private IComponentFactory _factory = default!;
    [Dependency] private IResourceCache _resources = default!;

    private record struct Port(Vector2 Offset, Texture Arrow);
    private Dictionary<Direction, Texture> _arrows = new();
    private Dictionary<(int Index, int Rotation), (Port Inlet, Port Outlet)> _ports = new();
    private Dictionary<Vector2i, ulong> _anchors = new();
    private List<Vector2i> _footprint = new();
    private List<(Vector2 Origin, int Width, Color Tint)> _rows = new();
    private List<Vector2> _outlines = new();
    private List<Vector2> _hatching = new();
    private List<Vector2> _extensionMarks = new();
    private List<Vector2i> _extensions = new();
    private List<Vector2> _screenLines = new();
    private StrategicMountLayout? _layout;
    private int _spacing;
    private bool _machines;
    private Dictionary<Vector2i, (StrategicMachineSite Site, StrategicMachineOffer Offer)> _sites = new();
    private StrategicMachineOffer? _machine;
    private int _rotation;
    private bool _tabletop;
    private bool _inspecting;
    private bool _selectedBlocked;
    private bool _hoverBlocked;
    private Vector2 _center;
    private Vector2 _extent;
    private float _zoom = 1;
    private Vector2 _offset;
    private Vector2 _pointer;
    private Vector2i? _hover;
    public Vector2i? Selected { get; private set; }
    public Vector2i? Source { get; private set; }
    public (StrategicMachineSite Site, StrategicMachineOffer Offer)? SelectedSite =>
        Source == null && Selected is { } tile && _sites.TryGetValue(tile, out var site) ? site : null;
    public StrategicMachineOffer? MovingMachine =>
        Source is { } tile && _sites.TryGetValue(tile, out var site) ? site.Offer : null;
    public event Action? Picked;

    public StrategicMountMap()
    {
        IoCManager.InjectDependencies(this);
        MouseFilter = MouseFilterMode.Stop;
        RectClipContent = true;
    }

    public void SetLayout(StrategicMountLayout layout, int spacing, bool machines, Vector2i? selected, Vector2i? source)
    {
        _layout = layout;
        _spacing = spacing;
        _machines = machines;
        Selected = selected;
        Source = source;
        _hover = null;
        _sites.Clear();
        _ports.Clear();
        if (machines)
        {
            foreach (var offer in layout.Machines)
            {
                if (offer.Size == Vector2i.One || !_protos.TryIndex<EntityPrototype>(offer.Prototype, out var proto))
                    continue;
                if (proto.TryComp<NuclearReactorComponent>(out var reactor, _factory))
                    AddPorts(offer.Index, reactor.InletPos, reactor.InletRot, reactor.OutletPos, reactor.OutletRot);
                else if (proto.TryComp<TurbineComponent>(out var turbine, _factory))
                    AddPorts(offer.Index, turbine.InletPos, turbine.InletRot, turbine.OutletPos, turbine.OutletRot);
            }
            foreach (var site in layout.Sites)
            {
                if (layout.Machines.Find(m => m.Index == site.Index) is { } offer)
                    _sites[site.Tile] = (site, offer);
            }
        }
        _rows.Clear();
        _outlines.Clear();
        _hatching.Clear();
        _extensionMarks.Clear();
        _extensions.Clear();
        var rim = new HashSet<Vector2i>();
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var (origin, chunk) in layout.Chunks)
        {
            for (var bits = chunk.Floor; bits != 0; bits &= bits - 1)
            {
                var index = BitOperations.TrailingZeroCount(bits);
                var tile = origin + new Vector2i(index % 8, index / 8);
                var bit = 1UL << index;
                var wall = (chunk.Walls & bit) != 0;
                if (wall)
                {
                    _hatching.Add(tile + Vector2i.Up);
                    _hatching.Add(tile + Vector2i.Right);
                }
                min = Vector2.Min(min, tile);
                max = Vector2.Max(max, tile + Vector2i.One);
                Edge(tile + Vector2i.Left, tile, tile + Vector2i.Up, wall);
                Edge(tile + Vector2i.Right, tile + Vector2i.Right, tile + Vector2i.One, wall);
                Edge(tile + Vector2i.Down, tile, tile + Vector2i.Right, wall);
                Edge(tile + Vector2i.Up, tile + Vector2i.Up, tile + Vector2i.One, wall);
            }
        }
        foreach (var tile in rim)
        {
            if (layout.Blocker(tile, spacing, source) != null)
                continue;
            _extensions.Add(tile);
            var center = (Vector2) tile + new Vector2(0.5f);
            _extensionMarks.Add(center - Vector2.UnitX * 0.3f);
            _extensionMarks.Add(center + Vector2.UnitX * 0.3f);
            _extensionMarks.Add(center - Vector2.UnitY * 0.3f);
            _extensionMarks.Add(center + Vector2.UnitY * 0.3f);
        }
        _center = (min + max) / 2;
        _extent = Vector2.Max(Vector2.One, max - min + new Vector2(2));

        void Edge(Vector2i neighbor, Vector2i start, Vector2i end, bool wall)
        {
            if (!layout.HasFloor(neighbor))
            {
                if (!machines && source == null)
                    rim.Add(neighbor);
            }
            else if (!wall || (layout.Chunks[StrategicMountLayout.Chunk(neighbor)].Walls & StrategicMountLayout.Bit(neighbor)) != 0)
                return;
            _outlines.Add(start);
            _outlines.Add(end);
        }
    }

    private void AddPorts(int index, Vector2 inlet, float inletRot, Vector2 outlet, float outletRot)
    {
        for (var turn = 0; turn < 4; turn++)
        {
            var rotation = Angle.FromDegrees(turn * 90);
            _ports[(index, turn)] = (MakePort(rotation, inlet, inletRot, true), MakePort(rotation, outlet, outletRot, false));
        }
    }

    private Port MakePort(Angle rotation, Vector2 position, float degrees, bool inlet)
    {
        var side = (rotation + Angle.FromDegrees(degrees)).GetCardinalDir();
        var flow = inlet ? side.GetOpposite() : side;
        if (!_arrows.TryGetValue(flow, out var arrow))
        {
            var path = $"/Textures/Interface/NavMap/beveled_arrow_{flow.ToString().ToLowerInvariant()}.png";
            _arrows[flow] = arrow = _resources.GetResource<TextureResource>(path).Texture;
        }
        return new Port(new Vector2(0.5f) + rotation.RotateVec(position) + side.ToVec() * 0.5f, arrow);
    }

    private Vector2i SnapPlacement(Vector2i tile)
    {
        foreach (var offset in _footprint)
        {
            var anchor = tile - offset;
            if (_anchors.TryGetValue(StrategicMountLayout.Chunk(anchor), out var mask) && (mask & StrategicMountLayout.Bit(anchor)) != 0)
                return anchor;
        }
        return tile;
    }

    private void UpdateRows(StrategicMountLayout layout)
    {
        _rows.Clear();
        _anchors.Clear();
        _footprint.Clear();
        if (!_inspecting && _machine is { } machine && machine.Size != Vector2i.One)
        {
            var min = StrategicMountLayout.FootprintMin(machine.Size, _rotation);
            var size = StrategicMountLayout.DisplaySize(machine.Size, _rotation);
            for (var x = 0; x < size.X; x++)
            for (var y = 0; y < size.Y; y++)
                _footprint.Add(min + new Vector2i(x, y));
            _footprint.Sort(static (a, b) => a.LengthSquared.CompareTo(b.LengthSquared));
        }
        foreach (var (origin, chunk) in layout.Chunks)
        {
            var floor = chunk.Floor & ~chunk.Walls;
            var candidates = _inspecting ? 0UL : floor;
            var obstructed = Source == null && !_tabletop ? candidates & chunk.Blocked : 0UL;
            for (var bits = candidates & ~obstructed; bits != 0; bits &= bits - 1)
            {
                var index = BitOperations.TrailingZeroCount(bits);
                var tile = origin + new Vector2i(index % 8, index / 8);
                if (Blocker(tile) != null)
                    obstructed |= 1UL << index;
            }
            _anchors[origin] = floor & ~obstructed;
        }
        foreach (var (origin, chunk) in layout.Chunks)
        {
            var floor = chunk.Floor & ~chunk.Walls;
            var clear = _anchors[origin];
            if (_footprint.Count != 0)
            {
                var edges = floor & ~clear;
                if (Source == null)
                    edges &= ~chunk.Blocked;
                for (var bits = edges; bits != 0; bits &= bits - 1)
                {
                    var index = BitOperations.TrailingZeroCount(bits);
                    var tile = origin + new Vector2i(index % 8, index / 8);
                    if (SnapPlacement(tile) != tile)
                        clear |= 1UL << index;
                }
            }
            var obstructed = floor & ~clear;
            for (var y = 0; y < 8; y++)
            {
                var x = 0;
                while (x < 8)
                {
                    var start = x++;
                    var tile = origin + new Vector2i(start, y);
                    var bit = StrategicMountLayout.Bit(tile);
                    if ((chunk.Floor & bit) == 0)
                        continue;
                    var (mask, tint) = (chunk.Walls & bit) != 0 ? (chunk.Walls, new Color(13, 27, 20)) :
                        (obstructed & bit) != 0 ? (obstructed, new Color(114, 63, 33)) : (clear, new Color(30, 78, 52));
                    while (x < 8 && (mask & (bit << (x - start))) != 0)
                        x++;
                    _rows.Add((tile, x - start, tint));
                }
            }
        }
        if (!_inspecting)
        {
            foreach (var tile in _extensions)
                _rows.Add((tile, 1, new Color(25, 75, 94)));
        }
    }

    private string? Blocker(Vector2i tile) => _machine is { } machine
        ? _layout?.MachineBlocker(tile, machine.Size, _rotation, Source, _tabletop)
        : _layout?.Blocker(tile, _spacing, Source);

    public string? Preview(StrategicMachineOffer? machine, int rotation, bool inspecting = false, bool tabletop = false)
    {
        var changed = _machine?.Size != machine?.Size || _rotation != rotation || _inspecting != inspecting || _tabletop != tabletop;
        _machine = machine;
        if (_rows.Count == 0 || changed)
        {
            _rotation = rotation;
            _tabletop = tabletop;
            _inspecting = inspecting;
            if (_layout != null)
                UpdateRows(_layout);
            if (_hover != null)
                _hover = PickTile(_pointer);
        }
        if (inspecting)
            return null;
        var error = Selected is { } tile ? Blocker(tile) : null;
        _selectedBlocked = error != null;
        _hoverBlocked = _hover == Selected ? _selectedBlocked : _hover is { } hover && Blocker(hover) != null;
        return error;
    }

    private float Scale => _zoom * MathF.Max(0.01f, MathF.Min((PixelWidth - 16) / _extent.X, (PixelHeight - 16) / _extent.Y));
    private Vector2 ToScreen(Vector2 tile) => (tile - _center - _offset) * new Vector2(Scale, -Scale) + (Vector2) PixelSize / 2;
    private Vector2 ToGrid(Vector2 pixel) => (pixel - (Vector2) PixelSize / 2) / new Vector2(Scale, -Scale) + _center + _offset;

    private void DrawLines(DrawingHandleScreen handle, List<Vector2> lines, Color color, float scale)
    {
        _screenLines.Clear();
        var offset = ToScreen(Vector2.Zero);
        var factor = new Vector2(scale, -scale);
        foreach (var point in lines)
            _screenLines.Add(point * factor + offset);
        if (_screenLines.Count != 0)
            handle.DrawPrimitives(DrawPrimitiveTopology.LineList, _screenLines, color);
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        handle.DrawRect(new UIBox2(Vector2.Zero, PixelSize), new Color(12, 14, 12));
        if (_layout == null)
            return;
        var scale = Scale;
        foreach (var (origin, width, tint) in _rows)
        {
            var pos = ToScreen(origin);
            var right = pos.X + width * scale;
            if (pos.X > PixelWidth || right < 0 || pos.Y < 0 || pos.Y - scale > PixelHeight)
                continue;
            if (scale < 12 * UIScale)
            {
                handle.DrawRect(new UIBox2(pos.X, pos.Y - scale, right, pos.Y), tint);
                continue;
            }
            for (var x = 0; x < width; x++)
            {
                var left = pos.X + x * scale;
                handle.DrawRect(new UIBox2(left, pos.Y - scale, left + scale - 1, pos.Y - 1), tint);
            }
        }
        if (scale >= 4 * UIScale)
            DrawLines(handle, _hatching, new Color(82, 153, 96), scale);
        DrawLines(handle, _outlines, new Color(136, 216, 141), scale);
        if (!_inspecting)
            DrawLines(handle, _extensionMarks, new Color(130, 221, 247), scale);
        var terminal = ToScreen((Vector2) _layout.Terminal + new Vector2(0.5f));
        handle.DrawCircle(terminal, 6 * UIScale, Color.Black);
        handle.DrawCircle(terminal, 4 * UIScale, Color.Cyan);
        if (_machines)
        {
            foreach (var (anchor, (site, offer)) in _sites)
            {
                var tint = anchor == Source || Source == null && anchor == Selected ? new Color(181, 226, 255) :
                    Source == null && anchor == _hover ? new Color(147, 205, 250) : new Color(95, 165, 219);
                DrawFootprint(handle, anchor, offer, site.Rotation, tint, installed: true);
            }
            if (SelectedSite != null || _machine == null)
                return;
            if (Selected is { } target)
                DrawFootprint(handle, target, _machine, _rotation, _selectedBlocked ? Color.OrangeRed : Color.Gold);
            if (_hover is { } hover && hover != Selected && (Source != null || !_sites.ContainsKey(hover)))
                DrawFootprint(handle, hover, _machine, _rotation, _hoverBlocked ? Color.OrangeRed : Color.White);
            return;
        }
        foreach (var slot in _layout.Slots)
        {
            var pos = ToScreen((Vector2) slot.Tile + new Vector2(0.5f));
            var radius = MathF.Max(4 * UIScale, scale * 0.4f);
            if (!_inspecting && slot.Tile != Source)
                handle.DrawCircle(pos, _spacing * scale, new Color(239, 163, 109, 170), false);
            handle.DrawCircle(pos, radius + 2 * UIScale, Color.Black);
            handle.DrawCircle(pos, radius, slot.Tile == Source ? Color.Cyan : Color.White);
            if (slot.Available)
                handle.DrawCircle(pos, radius * 0.6f, Color.Black);
        }
        if (Selected is { } selected)
        {
            var pos = ToScreen((Vector2) selected + new Vector2(0.5f));
            var radius = MathF.Max(8 * UIScale, scale * 0.65f);
            handle.DrawCircle(pos, radius, Color.Gold, false);
            handle.DrawCircle(pos, radius + 1, Color.Gold, false);
        }
        if (!_inspecting && _hover is { } tile)
        {
            var pos = ToScreen(tile);
            handle.DrawRect(new UIBox2(pos.X, pos.Y - scale, pos.X + scale, pos.Y),
                _hoverBlocked ? Color.OrangeRed : Color.White, false);
        }
    }

    private void DrawFootprint(DrawingHandleScreen handle, Vector2i tile, StrategicMachineOffer offer, int rotation, Color color,
        bool installed = false)
    {
        var origin = tile + StrategicMountLayout.FootprintMin(offer.Size, rotation);
        var size = StrategicMountLayout.DisplaySize(offer.Size, rotation);
        var min = ToScreen(origin + new Vector2i(0, size.Y));
        var max = ToScreen(origin + new Vector2i(size.X, 0));
        var bounds = new UIBox2(min, max);
        handle.DrawRect(bounds, installed ? new Color(30, 65, 96) : color.WithAlpha(0.25f));
        handle.DrawRect(bounds, color, false);
        var depth = MathF.Min(4 * UIScale, Scale * 0.3f);
        var front = rotation switch
        {
            0 => new UIBox2(min.X, max.Y - depth, max.X, max.Y),
            1 => new UIBox2(max.X - depth, min.Y, max.X, max.Y),
            2 => new UIBox2(min.X, min.Y, max.X, min.Y + depth),
            _ => new UIBox2(min.X, min.Y, min.X + depth, max.Y),
        };
        handle.DrawRect(front, color);
        if (tile == Selected && Math.Max(size.X, size.Y) * Scale < 12 * UIScale)
            handle.DrawCircle((min + max) / 2, 7 * UIScale, installed ? color : Color.Gold, false);
        if (_ports.TryGetValue((offer.Index, rotation), out var ports))
        {
            DrawPort(ports.Inlet);
            DrawPort(ports.Outlet);
        }

        void DrawPort(Port port)
        {
            var center = ToScreen(tile + port.Offset);
            var half = new Vector2(Math.Clamp(Scale * 0.35f, 3 * UIScale, 8 * UIScale));
            var outline = half + new Vector2(UIScale);
            handle.DrawTextureRect(port.Arrow, new UIBox2(center - outline, center + outline), Color.Black);
            handle.DrawTextureRect(port.Arrow, new UIBox2(center - half, center + half));
        }
    }

    private void UpdateHover(Vector2 pixel)
    {
        _pointer = pixel;
        var tile = PickTile(pixel);
        if (_hover == tile)
            return;
        _hover = tile;
        _hoverBlocked = Blocker(tile) != null;
    }

    private Vector2i PickTile(Vector2 pixel)
    {
        var grid = ToGrid(pixel);
        var tile = grid.Floored();
        if (_layout == null)
            return tile;
        if (Source != null)
            return SnapPlacement(tile);
        if (_machines)
        {
            foreach (var (anchor, (site, offer)) in _sites)
            {
                var local = tile - anchor - StrategicMountLayout.FootprintMin(offer.Size, site.Rotation);
                var size = StrategicMountLayout.DisplaySize(offer.Size, site.Rotation);
                if ((uint) local.X < size.X && (uint) local.Y < size.Y)
                    return anchor;
            }
            return SnapPlacement(tile);
        }
        if (Scale >= 8 * UIScale)
            return tile;
        var best = 16 * UIScale * UIScale;
        foreach (var slot in _layout.Slots)
        {
            var distance = Vector2.DistanceSquared(pixel, ToScreen((Vector2) slot.Tile + new Vector2(0.5f)));
            if (distance >= best)
                continue;
            best = distance;
            tile = slot.Tile;
        }
        return tile;
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);
        if (_layout == null)
            return;
        var before = ToGrid(args.RelativePixelPosition);
        _zoom = Math.Clamp(_zoom * MathF.Pow(1.3f, args.Delta.Y), 1, 16);
        _offset = _zoom == 1 ? Vector2.Zero : _offset + before - ToGrid(args.RelativePixelPosition);
        UpdateHover(args.RelativePixelPosition);
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (_layout != null)
            UpdateHover(args.RelativePixelPosition);
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        _hover = null;
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Handled || args.Function != EngineKeyFunctions.UIClick || _layout == null)
            return;
        Selected = PickTile(args.RelativePixelPosition);
        Picked?.Invoke();
        args.Handle();
    }
}
