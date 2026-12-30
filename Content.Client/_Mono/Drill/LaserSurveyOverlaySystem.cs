using System.Numerics;
using Content.Client._Mono.Sensors.UI;
using Content.Shared._Mono.Drill;
using Content.Shared.Hands.EntitySystems;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;

namespace Content.Client._Mono.Drill;

public sealed partial class LaserSurveyOverlaySystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IResourceCache _resources = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlays.AddOverlay(new LaserHud(this));
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay<LaserHud>();
        base.Shutdown();
    }

    private sealed class LaserHud(LaserSurveyOverlaySystem system) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.ScreenSpace;
        private const float GlowAlpha = 0.055f;
        private Color _ink = Color.FromHex("#7AFF73");
        private Font? _font;
        private string _label = string.Empty;
        private Vector2 _labelSize;
        private Vector2[]? _lastSteps;
        private int _lastIndex;

        protected override void Draw(in OverlayDrawArgs args)
        {
            if (args.ViewportControl is not { } viewport || system._player.LocalEntity is not { } user ||
                !system.TryComp<LaserSurveyComponent>(user, out var hud) || system._hands.GetActiveItem(user) != hud.Tool ||
                !system.TryComp<TransformComponent>(hud.Grid, out var grid) || grid.MapID != args.MapId ||
                system.Transform(user).MapID != args.MapId || hud.Veins.Length == 0)
                return;

            var handle = args.ScreenHandle;
            var progress = hud.Progress;
            var transform = system._transform.GetWorldMatrix(grid) * viewport.GetWorldToScreenMatrix();
            var tile = Vector2.TransformNormal(Vector2.UnitX, transform).Length();
            var size = MathF.Min(tile, 80f);
            _font ??= new VectorFont(system._resources.GetResource<FontResource>("/Fonts/RobotoMono/RobotoMono-Regular.ttf"), 11);
            if (hud.Steps.Length == 0)
            {
                var point = Vector2.Transform(hud.Veins[0], transform);
                RadarLockOverlay.DrawDiamond(handle, point, size * 0.21f, _ink);
                if (_lastSteps != hud.Veins)
                {
                    _lastSteps = hud.Veins;
                    _label = system.Loc.GetString($"{hud.Ore}-short");
                }
                DrawLabel(handle, point + new Vector2(size * 0.25f, -size * 0.25f));
                return;
            }
            if (progress.Index >= hud.Steps.Length)
                return;

            var center = Vector2.Transform(hud.Steps[progress.Index], transform);
            var next = progress.Index + (progress.NextCleared ? 2 : 1);
            var target = next < hud.Steps.Length ? hud.Steps[next] : hud.Veins[0];
            var course = Vector2.TransformNormal(target - hud.Steps[progress.Index], transform);
            if (course.LengthSquared() < 1f)
                return;

            var forward = Vector2.Normalize(course);
            var start = center + forward * (size * 0.5f);
            for (var i = next; i < hud.Steps.Length; i++)
            {
                var point = Vector2.Transform(hud.Steps[i], transform);
                Stroke(handle, start, point - forward * (size * 0.14f), _ink.WithAlpha(0.55f));
                var outgoing = i + 1 < hud.Steps.Length
                    ? Vector2.Normalize(Vector2.TransformNormal(hud.Steps[i + 1] - hud.Steps[i], transform))
                    : forward;
                var heading = Vector2.Normalize(forward + outgoing);
                DrawRung(handle, point, new Vector2(-heading.Y, heading.X) * size, heading * size);
                forward = outgoing;
                start = point + forward * (size * 0.14f);
            }

            var glow = _ink.WithAlpha(GlowAlpha);
            foreach (var vein in hud.Veins)
            {
                var point = Vector2.Transform(vein, transform);
                var radius = size * 0.21f;
                RadarLockOverlay.DrawDiamond(handle, point, radius + 1, glow);
                RadarLockOverlay.DrawDiamond(handle, point, radius - 1, glow);
                RadarLockOverlay.DrawDiamond(handle, point, radius, _ink);
            }

            DrawSight(handle, center, size, progress.Fracture);
            if (hud.Steps != _lastSteps || progress.Index != _lastIndex)
            {
                _lastSteps = hud.Steps;
                _lastIndex = progress.Index;
                _label = system.Loc.GetString("prospecting-step", ("ore", system.Loc.GetString($"{hud.Ore}-short")),
                    ("step", progress.Index + 1), ("total", hud.Steps.Length));
                _labelSize = handle.GetDimensions(_font, _label, 1f);
            }

            var label = center + (MathF.Abs(course.Y) > MathF.Abs(course.X)
                ? new Vector2(size * 0.5f + 5, -_labelSize.Y / 2)
                : new Vector2(-_labelSize.X / 2, -size * 0.4f - _labelSize.Y - 4));
            DrawLabel(handle, label);
        }

        private void DrawLabel(DrawingHandleScreen handle, Vector2 label)
        {
            handle.DrawString(_font!, label + Vector2.One, _label, Color.Black);
            handle.DrawString(_font!, label, _label, _ink);
        }

        private static void Stroke(DrawingHandleScreen handle, Vector2 from, Vector2 to, Color ink)
        {
            var edge = new Vector2(from.Y - to.Y, to.X - from.X);
            if (edge.Normalize() == 0f)
                return;

            var glow = ink.WithAlpha(ink.A * GlowAlpha);
            handle.DrawLine(from - edge, to - edge, glow);
            handle.DrawLine(from + edge, to + edge, glow);
            handle.DrawLine(from, to, ink);
        }

        private void DrawRung(DrawingHandleScreen handle, Vector2 point, Vector2 across, Vector2 forward)
        {
            var color = _ink.WithAlpha(0.8f);
            for (var side = -1; side <= 1; side += 2)
            {
                var end = point + across * (side * 0.32f);
                Stroke(handle, point + across * (side * 0.1f), end, color);
                Stroke(handle, end, end - forward * 0.07f, color);
            }
        }

        private void DrawSight(DrawingHandleScreen handle, Vector2 center, float size, byte fracture)
        {
            var radius = size * 0.27f;
            var glow = _ink.WithAlpha(GlowAlpha);
            handle.DrawCircle(center, radius + 1, glow, false);
            handle.DrawCircle(center, radius - 1, glow, false);
            handle.DrawCircle(center, radius, _ink, false);
            handle.DrawCircle(center, 2.5f, glow);
            handle.DrawCircle(center, 1.5f, _ink);
            for (var side = -1; side <= 1; side += 2)
            {
                var x = Vector2.UnitX * side;
                var y = Vector2.UnitY * side;
                Stroke(handle, center + x * radius, center + x * (size * 0.48f), _ink);
                Stroke(handle, center + y * radius, center + y * (size * 0.36f), _ink);
            }

            var inner = size * 0.21f;
            var last = center - Vector2.UnitY * inner;
            for (var i = 1; i <= fracture * 12; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / 48f);
                var point = center + new Vector2(sin, -cos) * inner;
                Stroke(handle, last, point, _ink);
                last = point;
            }
        }
    }
}
