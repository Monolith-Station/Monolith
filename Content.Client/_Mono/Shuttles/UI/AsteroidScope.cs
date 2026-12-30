using System.Numerics;
using Content.Client.Shuttles.UI;
using Content.Shared._Mono.Drill;
using Content.Shared.Shuttles.Systems;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Shuttles.UI;

internal sealed class AsteroidScope : BaseShuttleControl
{
    private static StyleBoxFlat Normal = new() { BackgroundColor = Color.Transparent };
    private static StyleBoxFlat Hover = new() { BackgroundColor = new Color(45, 56, 54) };
    private static StyleBoxFlat Active = new() { BackgroundColor = new Color(23, 65, 55) };

    private Font _font = new VectorFont(IoCManager.Resolve<IResourceCache>()
        .GetResource<FontResource>("/Fonts/RobotoMono/RobotoMono-Bold.ttf"), 12);
    private string _north = Loc.GetString("gunnery-emcon-north");
    private string _rangeText = string.Empty;
    private ScrollContainer _scroll;
    private BoxContainer _rows;
    private Action<NetEntity?> _survey;
    private List<Contact> _contacts = new();
    private int _nextNumber;
    private Hull? _ship;
    private Contact? _selected;
    private Contact? _hovered;
    private bool _revealSelection;
    private EntityCoordinates? _retryOrigin;
    private Vector2? _lastScan;
    private List<Entity<MapGridComponent>> _nearby = new();
    private Dictionary<EntityUid, Vector2> _scanPositions = new();
    private float _surveyRange;
    private float _maxSpeed;
    private float _retryDelay;
    private float _range = 20f;

    internal AsteroidScope(ScrollContainer scroll, BoxContainer rows, Action<NetEntity?> survey)
    {
        _scroll = scroll;
        _rows = rows;
        _survey = survey;
        SetSize = new Vector2(float.NaN);
        OnMouseExited += _ => Highlight(null);
    }

    internal void UpdateContacts(SurveyReadout survey)
    {
        _retryOrigin = null;
        _scanPositions.Clear();
        if (survey.Contacts == null && survey.Status is not (SurveyStatus.Offline or SurveyStatus.Lost or SurveyStatus.TooFast))
            return;

        _rows.RemoveAllChildren();
        _hovered = null;
        _selected = null;
        _ship = null;
        var previous = _contacts;
        _contacts = new();
        if (survey.Contacts is not { Length: > 0 })
            _nextNumber = 0;

        var transform = EntManager.System<SharedTransformSystem>();
        var origin = Vector2.Zero;
        if (survey.Origin is { } start && EntManager.TryGetEntity(start.NetEntity, out var ship) &&
            EntManager.TryGetComponent<MapGridComponent>(ship, out var grid))
        {
            var world = transform.GetWorldMatrix(ship.Value);
            origin = Vector2.Transform(start.Position, world);
            if (survey.Status == SurveyStatus.TooFast || survey is { Status: SurveyStatus.Empty, Asteroid.Valid: false })
            {
                _retryOrigin = new EntityCoordinates(ship.Value, start.Position);
                _lastScan = survey.Status == SurveyStatus.TooFast ? null : origin;
                _maxSpeed = survey.MaxSurveySpeed;
                _surveyRange = survey.SurveyRange;
                if (_lastScan != null)
                    NearbyChanged(_retryOrigin.Value, true);
                _retryDelay = 1f;
            }
            _ship = new Hull(ship.Value, GetRadarHull((ship.Value, grid)).Mesh, world * Matrix3x2.CreateTranslation(-origin));
        }

        var extent = 20f;
        foreach (var contact in survey.Contacts ?? [])
        {
            var id = contact.Asteroid;
            var code = previous.Find(c => c.Id == id)?.Code ??
                       Loc.GetString("prospecting-contact", ("number", (++_nextNumber).ToString("D2")));
            var angle = contact.Bearing * MathF.PI / 180f;
            var face = new Vector2(MathF.Sin(angle), MathF.Cos(angle)) * contact.Range;
            var target = new Contact(id, code, face);
            if (_ship != null && EntManager.TryGetEntity(id, out var uid) &&
                EntManager.TryGetComponent<MapGridComponent>(uid, out var rock))
            {
                var matrix = transform.GetWorldMatrix(uid.Value) * Matrix3x2.CreateTranslation(-origin);
                target.Hull = new Hull(uid.Value, GetRadarHull((uid.Value, rock)).Mesh, matrix);
                target.Center = Vector2.Transform(rock.LocalAABB.Center, matrix);
            }

            extent = MathF.Max(extent, MathF.Max(contact.Range, target.Center.Length()) + 3f);
            target.Row.AddChild(new BoxContainer
            {
                Orientation = BoxContainer.LayoutOrientation.Horizontal,
                Margin = new Thickness(10, 0),
                Children =
                {
                    Cell(code, Label.AlignMode.Left),
                    Cell(Loc.GetString("gunnery-emcon-bearing", ("value", contact.Bearing.ToString("D3"))), Label.AlignMode.Center),
                    Cell(Loc.GetString("prospecting-range", ("range", contact.Range.ToString("0.0"))), Label.AlignMode.Right),
                },
            });
            target.Row.OnPressed += _ => _survey(id);
            target.Row.OnMouseEntered += _ => Highlight(target);
            target.Row.OnMouseExited += _ => Highlight(null);
            _rows.AddChild(target.Row);
            _contacts.Add(target);
        }

        _range = MathF.Ceiling(extent / 10) * 10;
        _rangeText = Loc.GetString("prospecting-range", ("range", _range));
        Select(survey.Asteroid);
    }

    private static Label Cell(string text, Label.AlignMode align) => new()
    {
        Text = text,
        StyleClasses = { "ConsoleText" },
        Align = align,
        HorizontalExpand = true,
    };

    internal void Select(NetEntity? id)
    {
        _selected = _contacts.Find(c => c.Id == id);
        Highlight(null);
        _revealSelection = _selected != null;
    }

    private bool NearbyChanged(EntityCoordinates origin, bool capture = false)
    {
        var transform = EntManager.System<SharedTransformSystem>();
        var map = transform.ToMapCoordinates(origin);
        if (!capture && (_lastScan == null || Vector2.DistanceSquared(_lastScan.Value, map.Position) >= 1f))
            return true;

        var bounds = Box2.CenteredAround(map.Position, new Vector2(_surveyRange * 2));
        _nearby.Clear();
        Maps.FindGridsIntersecting(map.MapId, bounds, ref _nearby, approx: true, includeMap: false);
        var count = 0;
        var shuttles = EntManager.System<SharedShuttleSystem>();
        foreach (var (grid, tiles) in _nearby)
        {
            if (grid == origin.EntityId || !shuttles.CanDraw(grid))
                continue;
            var local = Vector2.Transform(map.Position, transform.GetInvWorldMatrix(grid));
            var closest = Vector2.Clamp(local, tiles.LocalAABB.BottomLeft, tiles.LocalAABB.TopRight);
            if (Vector2.DistanceSquared(local, closest) > _surveyRange * _surveyRange)
                continue;
            count++;
            if (capture)
                _scanPositions[grid] = local;
            else if (!_scanPositions.TryGetValue(grid, out var last) || Vector2.DistanceSquared(last, local) >= 1f)
                return true;
        }
        return count != _scanPositions.Count;
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        if (_retryOrigin is { } origin && VisibleInTree && (_retryDelay -= args.DeltaSeconds) <= 0f)
        {
            _retryDelay = 1f;
            if (origin.IsValid(EntManager) &&
                EntManager.System<SharedPhysicsSystem>().GetMapLinearVelocity(origin).LengthSquared() <= _maxSpeed * _maxSpeed &&
                NearbyChanged(origin))
            {
                _retryOrigin = null;
                _survey(null);
            }
        }

        if (!_revealSelection || _selected?.Row is not { IsArrangeValid: true } row || !_scroll.IsArrangeValid)
            return;

        _revealSelection = false;
        var top = row.Position.Y;
        var bottom = top + row.Height - _scroll.Height;
        _scroll.VScroll = Math.Clamp(_scroll.VScroll, MathF.Min(bottom, top), top);
    }

    private void Highlight(Contact? hovered)
    {
        _hovered = hovered;
        DefaultCursorShape = hovered == null ? CursorShape.Arrow : CursorShape.Hand;
        foreach (var contact in _contacts)
            contact.Row.StyleBoxOverride = contact == _selected ? Active : contact == hovered ? Hover : Normal;
    }

    private float Radius => MathF.Max(1f, Math.Min(PixelWidth, PixelHeight) / 2f - 16f * UIScale);
    private Matrix3x2 View => Matrix3x2.CreateScale(Radius / _range, -Radius / _range) *
                               Matrix3x2.CreateTranslation(PixelSize / 2f);

    protected override void Draw(DrawingHandleScreen handle)
    {
        var center = PixelSize / 2f;
        var radius = Radius;
        var grid = new Color(31, 56, 48);
        var tick = new Color(109, 163, 151);
        handle.DrawLine(new Vector2(0, center.Y), new Vector2(PixelWidth, center.Y), grid);
        handle.DrawLine(new Vector2(center.X, 0), new Vector2(center.X, PixelHeight), grid);
        var rings = _range / 10;
        for (var i = 1; i <= rings; i++)
            handle.DrawCircle(center, radius * i / rings, i == rings ? tick : Color.ToSrgb(grid), false);
        for (var i = 0; i < 36; i++)
        {
            var dir = Angle.FromDegrees(i * 10).ToVec();
            handle.DrawLine(center + dir * radius, center + dir * (radius - (i % 3 == 0 ? 8 : 4) * UIScale), tick);
        }
        handle.DrawString(_font, new Vector2(center.X - 5 * UIScale, 4 * UIScale), _north, UIScale, tick);
        handle.DrawString(_font, new Vector2(6, 4) * UIScale, _rangeText, UIScale, tick);

        var view = View;
        if (_ship is { } ship)
            ship.Draw(handle, view, new Color(57, 65, 65), Color.LightGray);
        foreach (var contact in _contacts)
        {
            var selected = contact == _selected;
            var color = contact == _hovered ? Color.White : selected ? SpectrumTrace.Surface : new Color(165, 185, 183);
            contact.Hull?.Draw(handle, view, selected ? new Color(20, 69, 57) : new Color(32, 42, 43), color);
            var face = Vector2.Transform(contact.Face, view);
            if (selected || contact == _hovered)
            {
                handle.DrawLine(center, face, color);
                handle.DrawCircle(face, 3 * UIScale, color);
            }
            var at = Vector2.Transform(contact.Center, view) - handle.GetDimensions(_font, contact.Code, UIScale) / 2f;
            handle.DrawString(_font, at + Vector2.One, contact.Code, UIScale, Color.Black);
            handle.DrawString(_font, at, contact.Code, UIScale, color);
        }
        handle.DrawCircle(center, 3 * UIScale, Color.White);
    }

    private Contact? Pick(Vector2 mouse)
    {
        var view = View;
        var nearest = 18f * 18f * UIScale * UIScale;
        Contact? label = null;
        foreach (var contact in _contacts)
        {
            var distance = Vector2.DistanceSquared(mouse, Vector2.Transform(contact.Center, view));
            if (distance >= nearest)
                continue;
            nearest = distance;
            label = contact;
        }
        if (label != null)
            return label;

        foreach (var contact in _contacts)
        {
            if (contact.Hull is not { } hull || !EntManager.TryGetComponent<MapGridComponent>(hull.Grid, out var grid) ||
                !Matrix3x2.Invert(hull.Matrix * view, out var inverse))
                continue;

            var tile = (Vector2.Transform(mouse, inverse) / grid.TileSize).Floored();
            if (Maps.TryGetTileRef(hull.Grid, grid, tile, out var hit) && !hit.Tile.IsEmpty)
                return contact;
        }
        return null;
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        var target = Pick(args.RelativePixelPosition);
        if (_hovered != target)
            Highlight(target);
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Handled || args.Function != EngineKeyFunctions.UIClick || Pick(args.RelativePixelPosition) is not { } target)
            return;
        _survey(target.Id);
        args.Handle();
    }

    private sealed class Contact(NetEntity id, string code, Vector2 face)
    {
        public NetEntity Id = id;
        public string Code = code;
        public Vector2 Face = face;
        public Vector2 Center = face;
        public Hull? Hull;
        public ContainerButton Row = new() { SetHeight = 30, DefaultCursorShape = CursorShape.Hand };
    }

    private sealed record Hull(EntityUid Grid, GridDrawData Mesh, Matrix3x2 Matrix)
    {
        public void Draw(DrawingHandleScreen handle, Matrix3x2 view, Color fill, Color line)
        {
            DrawGridMesh(handle, Matrix * view, Mesh, Color.ToSrgb(fill), true);
            DrawGridMesh(handle, Matrix * view, Mesh, line, false);
        }
    }
}
