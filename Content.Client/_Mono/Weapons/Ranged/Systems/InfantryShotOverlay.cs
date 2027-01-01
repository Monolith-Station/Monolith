using System.Numerics;
using System.Runtime.InteropServices;
using Content.Client.Overlays;
using Content.Client.Viewport;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Weapons.Ranged.Systems;

internal sealed class InfantryShotOverlay : Overlay
{
    private InfantryShotVisualsSystem _system;
    private IEyeManager _eye;
    private IOverlayManager _overlays;
    private ShaderInstance _shader;
    private static ProtoId<ShaderPrototype> ShaderId = "MonoInfantryShot";
    private List<DrawVertexUV2DColor> _vertices = new(3456);

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public InfantryShotOverlay(InfantryShotVisualsSystem system, IEyeManager eye, IOverlayManager overlays, IPrototypeManager prototypes)
    {
        _system = system;
        _eye = eye;
        _overlays = overlays;
        _shader = prototypes.Index(ShaderId).Instance();
        ZIndex = -2;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        _vertices.Clear();
        if (args.Viewport.Eye == _eye.CurrentEye)
        {
            var nvg = _overlays.TryGetOverlay<NightVisionOverlay>(out var vision) && vision.GogglesEnabled;
            _system.Draw(this, args, nvg);
        }
        else if (args.Viewport.Eye is ScalingViewport.ZEye)
            _system.DrawCrossingTracers(this, args);

        if (_vertices.Count == 0)
            return;

        args.WorldHandle.UseShader(_shader);
        args.WorldHandle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White, CollectionsMarshal.AsSpan(_vertices));
        args.WorldHandle.UseShader(null);
    }

    internal void AddSmoke(Smoke smoke, float life)
    {
        var delta = smoke.Finish - smoke.Start;
        var normal = Vector2.Normalize(new Vector2(-delta.Y, delta.X)) * smoke.Profile.SmokeWidth * (1.3f - 0.6f * life);
        var alpha = smoke.Profile.SmokeOpacity * life * life;
        AddQuad(smoke.Start - normal, smoke.Finish - normal, smoke.Finish + normal, smoke.Start + normal,
            -1f, 1f, Color.White.WithAlpha(alpha), 0f, smoke.StartPhase);
    }

    internal void AddHeat(Vector2 point, float width, float strength)
    {
        var x = new Vector2(width, 0);
        var y = new Vector2(0, width);
        AddQuad(point - x - y, point + x - y, point + x + y, point - x + y, -1f, 1f,
            Color.White.WithAlpha(Math.Clamp(strength, 0f, 1f)), 1f);
    }

    internal void AddTracer(Vector2 start, Vector2 end, float width, Color color, bool secondaryPellet)
    {
        if (start == end)
            return;
        if (secondaryPellet)
            color = color.WithAlpha(color.A * 0.45f);

        var delta = end - start;
        var side = Vector2.Normalize(new Vector2(-delta.Y, delta.X)) * width;
        AddQuad(start - side, end - side, end + side, start + side, 0f, 1f, color, 2f);
    }

    internal void AddMuzzle(Vector2 origin, Vector2 direction, InfantryShotVisualProfilePrototype profile,
        float life, float scale, float strength)
    {
        var side = new Vector2(-direction.Y, direction.X) * profile.MuzzleWidth * scale;
        var tip = origin + direction * profile.MuzzleLength * scale * (1.15f - life * 0.15f);
        AddQuad(origin - side, tip - side, tip + side, origin + side, 0f, 1f,
            profile.LightColor.WithAlpha(Math.Clamp(life * 1.6f, 0f, 1f) * strength), scale < 1f ? 3f : 4f, life);
    }

    internal void AddMuzzleSmoke(Vector2 origin, Vector2 direction, InfantryShotVisualProfilePrototype profile,
        float life, float scale, float strength, float phase)
    {
        var age = 1f - life;
        var size = scale < 1f ? scale : profile.MuzzleSmokeSize;
        var side = new Vector2(-direction.Y, direction.X) * profile.MuzzleWidth * size * (0.5f + age * 1.1f);
        var center = origin + direction * profile.MuzzleLength * scale * (0.32f + age * 0.6f) + Vector2.UnitY * age * 0.14f;
        var span = direction * profile.MuzzleLength * size * (0.18f + age * 0.38f);
        var opacity = profile.MuzzleSmokeOpacity * strength * Math.Clamp(age * 6f, 0f, 1f) * life * life;
        AddQuad(center - span - side, center + span - side, center + span + side, center - span + side,
            -1f, 1f, Color.White.WithAlpha(opacity), 0f, phase);
    }

    private void AddQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float u0, float u1, Color data, float kind, float seed = 0f)
    {
        var mode = new Vector2(kind, seed);
        var va = new DrawVertexUV2DColor(a, new Vector2(u0, -1f), data) { UV2 = mode };
        var vb = new DrawVertexUV2DColor(b, new Vector2(u1, -1f), data) { UV2 = mode };
        var vc = new DrawVertexUV2DColor(c, new Vector2(u1, 1f), data) { UV2 = mode };
        var vd = new DrawVertexUV2DColor(d, new Vector2(u0, 1f), data) { UV2 = mode };
        _vertices.Add(va);
        _vertices.Add(vb);
        _vertices.Add(vc);
        _vertices.Add(va);
        _vertices.Add(vc);
        _vertices.Add(vd);
    }

    internal record struct Smoke(Vector2 Start, Vector2 Finish, float StartPhase, double End, InfantryShotVisualProfilePrototype Profile);
}
