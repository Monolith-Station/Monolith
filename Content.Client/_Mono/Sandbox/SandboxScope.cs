using System.Numerics;
using Content.Shared._Mono.Sandbox;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Input;

namespace Content.Client._Mono.Sandbox;

public sealed class SandboxScope : Control
{
    public SandboxState? State { get; private set; }
    private List<UIBox2> _occupied = new();
    private List<string> _names = new();
    private List<string> _numbers = new();
    private string[] _points = new string[SandboxPlan.MaxPoints];
    public Vector2? Aim;
    public List<Vector2> Route = new();
    public List<NetEntity> Tracks = new();
    public HashSet<NetEntity> Selection = new();
    public event Action<Vector2>? Pick;
    public event Action<Vector2>? Hover;
    public event Action? Zoom;
    public event Action? WaypointMoved;
    public float Radius { get; private set; } = 6000;
    public int RingSpacing
    {
        get
        {
            var minimum = Radius / 6;
            var step = 10;
            while (step * 10 < minimum)
                step *= 10;
            if (minimum <= step * 2)
                return step * 2;
            return minimum <= step * 5 ? step * 5 : step * 10;
        }
    }
    private Vector2 _pan;
    private Vector2? _press;
    private Vector2 _start;
    private bool _dragging;
    private int _waypoint = -1;
    private Vector2 _preview;
    private Font _font;
    private Color _background = Color.FromHex("#0b100f");
    private Color _grid = Color.ToSrgb(Color.FromHex("#31453f"));
    private Color _own = Color.FromHex("#93e1ae");
    private Color _track = Color.FromHex("#b4cbd1");
    private Color _selected = Color.FromHex("#ffab67");

    public SandboxScope()
    {
        var cache = IoCManager.Resolve<IResourceCache>();
        _font = new VectorFont(cache.GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 10);
        MouseFilter = MouseFilterMode.Stop;
        RectClipContent = true;
        for (var i = 0; i < _points.Length; i++)
            _points[i] = (i + 1).ToString();
    }

    public void SetState(SandboxState state)
    {
        State = state;
        _names.Clear();
        _numbers.Clear();
        foreach (var contact in state.Tracks)
            _names.Add(contact.Name ?? contact.Id.ToString());
        foreach (var missile in state.Missiles)
            _numbers.Add(missile.Flaring ? Loc.GetString("sandbox-scope-flare", ("number", missile.Flight)) : missile.Flight.ToString());
    }

    private Vector2 Origin => State?.Origin ?? Vector2.Zero;
    private float Scale => MathF.Max(1, Math.Min(PixelSize.X, PixelSize.Y)) / (2 * Radius);
    private Vector2 Screen(Vector2 point) => PixelSize / 2f + (point - Origin - _pan) * new Vector2(Scale, -Scale);
    private Vector2 World(Vector2 point) => Origin + _pan + (point - PixelSize / 2f) / new Vector2(Scale, -Scale);

    public void Recenter() => _pan = Vector2.Zero;

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        handle.DrawRect(new UIBox2(Vector2.Zero, PixelSize), _background);
        if (State == null)
            return;
        var origin = Screen(Origin);
        handle.DrawLine(new Vector2(origin.X, 0), new Vector2(origin.X, PixelSize.Y), _grid);
        handle.DrawLine(new Vector2(0, origin.Y), new Vector2(PixelSize.X, origin.Y), _grid);
        var near = Vector2.Distance(origin, Vector2.Clamp(origin, Vector2.Zero, PixelSize));
        var far = Vector2.Max(Vector2.Abs(origin), Vector2.Abs(PixelSize - origin)).Length();
        var spacing = RingSpacing * Scale;
        var first = Math.Max(1, (int)MathF.Ceiling(near / spacing));
        var last = (int)(MathF.Min(far, State.Range * Scale) / spacing);
        for (var i = first; i <= last; i++)
            handle.DrawCircle(origin, spacing * i, _grid, false);
        handle.DrawCircle(origin, 4 * UIScale, _own);
        _occupied.Clear();
        foreach (var contact in State.Tracks)
        {
            var marker = Screen(contact.Position);
            if (OnScreen(marker))
                _occupied.Add(UIBox2.FromDimensions(marker - new Vector2(4), new Vector2(8)));
        }
        var previous = origin;
        for (var i = 0; i < Route.Count; i++)
        {
            var moving = i == _waypoint && _dragging;
            var point = moving ? _preview : Screen(Route[i]);
            handle.DrawLine(previous, point, _own);
            handle.DrawCircle(point, 4 * UIScale, _own, moving);
            LabelAt(handle, point, _points[i], _own);
            previous = point;
        }
        if (Aim is { } aim)
        {
            var point = Screen(aim);
            handle.DrawLine(previous, point, _selected);
            handle.DrawCircle(point, 8 * UIScale, _selected, false);
        }
        for (var i = 0; i < State.Tracks.Length; i++)
        {
            var contact = State.Tracks[i];
            var point = Screen(contact.Position);
            if (!OnScreen(point))
                continue;
            var color = Tracks.Contains(contact.Id) ? _selected : _track;
            var d = new Vector2(3 * UIScale);
            handle.DrawRect(new UIBox2(point - d, point + d), color, contact.Locked);
            LabelAt(handle, point, _names[i], color);
        }
        for (var i = 0; i < State.Missiles.Length; i++)
        {
            var missile = State.Missiles[i];
            var point = Screen(missile.Position);
            if (!OnScreen(point))
                continue;
            var color = Selection.Contains(missile.Id) ? Color.White : _own;
            handle.DrawCircle(point, 2.5f * UIScale, color);
            LabelAt(handle, point, _numbers[i], missile.Flaring ? _selected : color);
        }
    }

    private void LabelAt(DrawingHandleScreen handle, Vector2 point, string text, Color color)
    {
        if (!OnScreen(point))
            return;
        var size = handle.GetDimensions(_font, text, UIScale) + new Vector2(3);
        var gap = 6 * UIScale;
        for (var i = 0; i < 4; i++)
        {
            var offset = new Vector2((i & 1) == 0 ? gap : -gap - size.X, i < 2 ? -gap - size.Y : gap);
            var box = UIBox2.FromDimensions(point + offset, size);
            if (box.Left < 0 || box.Top < 0 || box.Right > PixelSize.X || box.Bottom > PixelSize.Y)
                continue;
            var overlap = false;
            foreach (var prior in _occupied)
            {
                if (!prior.Intersects(box))
                    continue;
                overlap = true;
                break;
            }
            if (overlap)
                continue;
            _occupied.Add(box);
            handle.DrawString(_font, new Vector2(box.Left + 1, box.Top + 1), text, UIScale, color);
            return;
        }
    }

    private bool OnScreen(Vector2 point) => point.X >= 0 && point.Y >= 0 && point.X <= PixelSize.X && point.Y <= PixelSize.Y;

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Handled || args.Function != EngineKeyFunctions.UIClick)
            return;
        var mouse = args.RelativePixelPosition;
        _press = mouse;
        _start = _pan;
        _dragging = false;
        _waypoint = -1;
        var nearest = 9 * UIScale;
        for (var i = 0; i < Route.Count; i++)
        {
            var point = Screen(Route[i]);
            var distance = Vector2.Distance(mouse, point);
            if (distance > nearest || !OnScreen(point))
                continue;
            nearest = distance;
            _waypoint = i;
            _start = point - mouse;
        }
        args.Handle();
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function != EngineKeyFunctions.UIClick || _press == null)
            return;
        _press = null;
        var mouse = args.RelativePixelPosition;
        if (_dragging && _waypoint >= 0 && _waypoint < Route.Count && OnScreen(mouse))
        {
            Route[_waypoint] = World(Vector2.Clamp(mouse + _start, Vector2.Zero, PixelSize));
            WaypointMoved?.Invoke();
        }
        else if (!_dragging && OnScreen(mouse))
            Pick?.Invoke(World(mouse));
        _waypoint = -1;
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        var mouse = args.RelativePixelPosition;
        if (_press is { } start)
        {
            var delta = mouse - start;
            _dragging |= delta.LengthSquared() > 9f * UIScale * UIScale;
            if (!_dragging)
                return;
            if (_waypoint >= 0)
                _preview = Vector2.Clamp(mouse + _start, Vector2.Zero, PixelSize);
            else
                _pan = _start - delta / new Vector2(Scale, -Scale);
        }
        else
            Hover?.Invoke(World(mouse));
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);
        if (State == null || _press != null || args.Delta.Y == 0)
            return;
        var point = World(args.RelativePixelPosition);
        Radius = Math.Clamp(Radius * (args.Delta.Y > 0 ? 0.8f : 1.25f), 100f, State.Range);
        _pan += point - World(args.RelativePixelPosition);
        Zoom?.Invoke();
        args.Handle();
    }
}
