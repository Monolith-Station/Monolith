using System.Numerics;
using Content.Shared._Mono.Drill;
using Robust.Client.Graphics;

namespace Content.Client.Shuttles.UI;

public partial class ShuttleNavControl
{
    private SurveyReadout? _plot;
    private SeamMark? _seam;
    private string _cutLabel = string.Empty;
    private float _cutLabelWidth;
    private int _cutIndex;
    private float _unplottedMinimum;

    internal void PlotSeam(SurveyReadout? survey, int index)
    {
        if (survey == null)
        {
            if (_plot == null)
                return;

            _plot = null;
            _seam = null;
            RestoreSurveyZoom();
            return;
        }

        if (_unplottedMinimum == 0)
            _unplottedMinimum = WorldMinRange;

        WorldMinRange = MathF.Min(8f, WorldMinRange);
        _plot = survey;
        _seam = survey.Marks[index];
        _cutIndex = -1;
    }

    private void RestoreSurveyZoom()
    {
        var minimum = MathF.Min(_unplottedMinimum, WorldMaxRange);
        if (minimum <= 0 || ActualRadarRange < minimum)
            return;

        WorldMinRange = minimum;
        _unplottedMinimum = 0;
    }

    private void DrawSurvey(DrawingHandleScreen handle, Matrix3x2 worldToView)
    {
        if (_plot is not { } survey || _seam == null)
        {
            if (_unplottedMinimum > 0)
                RestoreSurveyZoom();
            return;
        }

        if (!EntManager.TryGetEntity(survey.Asteroid, out var asteroid) ||
            !_visibleGridsSet.Contains(asteroid.Value))
            return;

        if (_cutIndex != _seam.Index)
        {
            _cutIndex = _seam.Index;
            var name = Loc.GetString(survey.Drill == null ? "prospecting-mark" : "prospecting-cut",
                ("ore", Loc.GetString(_seam.Ore)));
            _cutLabel = Loc.GetString("prospecting-step", ("ore", name), ("step", _cutIndex + 1), ("total", _seam.Steps.Length));
            _cutLabelWidth = handle.GetDimensions(Font, _cutLabel, UIScale).X;
        }

        var ink = Color.Cyan;
        var rock = _transform.GetWorldMatrix(asteroid.Value) * worldToView;
        var support = Vector2.Transform(_seam.Support, rock);
        var detailed = MinimapScale >= 5f * UIScale;
        if (detailed && survey.Drill is { } net && EntManager.TryGetEntity(net, out var drill))
        {
            var head = _transform.GetWorldMatrix(drill.Value) * worldToView;
            var box = Box2.CenteredAround(survey.DrillOffsets, survey.DrillSize);
            var tl = Vector2.Transform(box.TopLeft, head);
            var tr = Vector2.Transform(box.TopRight, head);
            var bl = Vector2.Transform(box.BottomLeft, head);
            var br = Vector2.Transform(box.BottomRight, head);
            handle.DrawLine(tl, tr, ink);
            handle.DrawLine(tr, br, ink);
            handle.DrawLine(br, bl, ink);
            handle.DrawLine(bl, tl, ink);
        }

        var at = support + new Vector2(12, -9) * UIScale;
        if (detailed)
        {
            var last = support;
            var path = ink.WithAlpha(0.65f);
            var next = _seam.Index + (_seam.NextCleared ? 2 : 1);
            for (var i = next; i < _seam.Steps.Length; i++)
            {
                var point = Vector2.Transform(_seam.Steps[i], rock);
                if (point.X > support.X && MathF.Abs(point.Y - support.Y) < 12 * UIScale)
                    at.X = support.X - 12 * UIScale - _cutLabelWidth;
                handle.DrawLine(last, point, path);
                handle.DrawCircle(point, 3f * UIScale, path, false);
                last = point;
            }
            foreach (var vein in _seam.Veins)
            {
                var point = Vector2.Transform(vein, rock);
                if (point.X > support.X && MathF.Abs(point.Y - support.Y) < 12 * UIScale)
                    at.X = support.X - 12 * UIScale - _cutLabelWidth;
                handle.DrawLine(last, point, path);
                handle.DrawCircle(point, 3f * UIScale, ink);
                last = point;
            }
            if (_seam.Fracture > 0)
            {
                var end = next < _seam.Steps.Length ? _seam.Steps[next] : _seam.Veins[0];
                handle.DrawLine(support, Vector2.Lerp(support, Vector2.Transform(end, rock), _seam.Fracture * 0.25f), Color.White);
            }
        }

        var radius = Math.Clamp(MinimapScale * 0.45f, 4f * UIScale, 8f * UIScale);
        handle.DrawCircle(support, radius, ink, false);
        if (_seam.Fracture > 0)
        {
            var outer = radius + 2f * UIScale;
            var previous = support - Vector2.UnitY * outer;
            for (var i = 1; i <= _seam.Fracture * 8; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / 32f);
                var next = support + new Vector2(sin, -cos) * outer;
                handle.DrawLine(previous, next, Color.White);
                previous = next;
            }
        }
        if (!detailed)
        {
            var end = support + new Vector2(32, -18) * UIScale;
            handle.DrawLine(support, end, ink);
            at = end + new Vector2(4, -10) * UIScale;
        }
        handle.DrawString(Font, at + Vector2.One, _cutLabel, UIScale, Color.Black);
        handle.DrawString(Font, at, _cutLabel, UIScale, ink);
    }
}
