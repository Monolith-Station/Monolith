using System.Numerics;
using Content.Shared._Mono.Sensors;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Sensors.UI;

public sealed partial class SensorsArcDisplay : Control
{
    private const int ConeSegments = 24;
    private readonly Vector2[] _coneVertices = new Vector2[ConeSegments + 2];
    private readonly List<(float CenterDeg, float WidthDeg, Color Color)> _arcs = [];
    private readonly List<(float Bearing, bool IlluminatorOnly, bool DatalinkOnly, bool Stale)> _contacts = [];
    private readonly List<(float CenterDeg, float WidthDeg, float Intensity)> _chaffArcs = [];

    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IResourceCache _resources = default!;
    private readonly Font _font;
    private readonly string[] _directions =
    [
        Loc.GetString("gunnery-emcon-north"), Loc.GetString("gunnery-emcon-east"),
        Loc.GetString("gunnery-emcon-south"), Loc.GetString("gunnery-emcon-west"),
    ];
    private static readonly Color DatalinkColor = Color.FromHex("#FFAA33");
    private static readonly Color IlluminatorColor = Color.FromHex("#4488FF");

    public SensorsArcDisplay()
    {
        IoCManager.InjectDependencies(this);
        _font = new VectorFont(_resources.GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 10);
        MinSize = new Vector2(180, 180);
        HorizontalExpand = false;
        VerticalExpand = false;
    }

    public void Clear()
    {
        _arcs.Clear();
        _contacts.Clear();
        _chaffArcs.Clear();
    }

    public void AddArc(float bearing, float width, SensorType type, bool active)
    {
        var color = type switch
        {
            SensorType.ActiveRadar when active => Color.Lime.WithAlpha(0.4f),
            SensorType.ActiveRadar => Color.Gold.WithAlpha(0.22f),
            SensorType.PassiveRadar => Color.LightBlue.WithAlpha(0.3f),
            _ => Color.OrangeRed.WithAlpha(0.3f),
        };
        _arcs.Add((bearing, width, color));
    }

    public void Update(SensorsBuiState state, TimeSpan curTime)
    {
        Clear();
        foreach (var c in state.Contacts)
            _contacts.Add((c.BearingDegrees, c.IsIlluminator, c.IsDatalink, SensorsControl.IsStale(c, curTime)));

        foreach (var a in state.ChaffArcs)
        {
            if (a.Intensity >= 0.05f)
                _chaffArcs.Add((WorldToDisplay(a.CenterDegrees), a.WidthDegrees, a.Intensity));
        }
    }

    private static float WorldToDisplay(float worldDeg)
    {
        var d = (90f - worldDeg) % 360f;
        if (d < 0f)
            d += 360f;
        return d;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        var size = PixelSize;
        if (size.X < 4 || size.Y < 4)
            return;

        var center = size / 2f;
        var radius = MathF.Min(size.X, size.Y) * 0.39f;
        for (var i = 0; i < _directions.Length; i++)
        {
            var text = _directions[i];
            var pos = center + BearingToScreen(i * 90f) * (radius + 10f * UIScale);
            handle.DrawString(_font, pos - handle.GetDimensions(_font, text, UIScale) / 2f, text, UIScale, Color.LightGray);
        }
        var arcRadius = radius * 0.5f;

        handle.DrawCircle(center, radius, Color.FromHex("#0a0a0a"), filled: true);
        handle.DrawCircle(center, radius, Color.FromHex("#1a3a1a"), filled: false);

        handle.DrawLine(center - new Vector2(radius, 0), center + new Vector2(radius, 0), Color.FromHex("#1a3a1a"));
        handle.DrawLine(center - new Vector2(0, radius), center + new Vector2(0, radius), Color.FromHex("#1a3a1a"));

        foreach (var (centerDeg, widthDeg, color) in _arcs)
        {
            DrawCone(handle, center, arcRadius, centerDeg, widthDeg, color);
        }

        foreach (var (bearing, illuminatorOnly, datalinkOnly, stale) in _contacts)
        {
            var dir = BearingToScreen(bearing);

            Color color;
            if (stale)
                color = Color.Red.WithAlpha(0.85f);
            else if (illuminatorOnly)
                color = IlluminatorColor.WithAlpha(0.9f);
            else if (datalinkOnly)
                color = DatalinkColor.WithAlpha(0.9f);
            else
                color = Color.Lime.WithAlpha(0.85f);

            if (datalinkOnly)
            {
                var outer = center + dir * radius;
                var inner = center + dir * (radius * 0.9f);
                handle.DrawLine(inner, outer, color);
            }
            else
            {
                handle.DrawLine(center, center + dir * radius, color);
            }
        }
        var currentTime = _timing.CurTime.TotalSeconds;

        foreach (var (centerDeg, widthDeg, intensity) in _chaffArcs)
        {
            var solid = intensity >= 0.92f;
            var visible = solid;
            if (!solid)
            {
                var period = MathHelper.Lerp(0.70f, 0.08f, intensity);
                var phase = (float)(currentTime % period) / period;
                visible = phase < 0.55f;
            }

            if (!visible)
                continue;

            var alpha = MathHelper.Lerp(0.20f, 0.55f, intensity);
            var yellow = Color.FromHex("#FFCC00").WithAlpha(alpha);
            DrawCone(handle, center, radius * 0.7f, centerDeg, widthDeg, yellow);
        }

        handle.DrawCircle(center, 3f, Color.Lime, filled: true);
    }

    private void DrawCone(
        DrawingHandleScreen handle,
        Vector2 center,
        float radius,
        float centerDeg,
        float widthDeg,
        Color color)
    {
        var half = widthDeg * 0.5f;
        var verts = _coneVertices;
        verts[0] = center;

        for (var i = 0; i <= ConeSegments; i++)
        {
            var t = i / (float)ConeSegments;
            var deg = centerDeg - half + widthDeg * t;
            verts[i + 1] = center + BearingToScreen(deg) * radius;
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, verts, color);

        var edge = Color.White.WithAlpha(0.25f);
        handle.DrawLine(center, verts[1], edge);
        handle.DrawLine(center, verts[^1], edge);
    }

    private static Vector2 BearingToScreen(float displayDeg)
    {
        var rad = displayDeg * MathF.PI / 180f;
        return new Vector2(MathF.Sin(rad), -MathF.Cos(rad));
    }
}
