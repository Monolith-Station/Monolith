using System.Numerics;
using Content.Shared._Mono.Drill;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.Shuttles.UI;

internal sealed class SpectrumTrace : Control
{
    internal static Color Surface => new(131, 229, 204);
    internal static Color Buried => new(255, 208, 131);

    private Font _font = new VectorFont(IoCManager.Resolve<IResourceCache>()
        .GetResource<FontResource>("/Fonts/RobotoMono/RobotoMono-Bold.ttf"), 12);
    private SpectrumSweep _sweep = new();
    private List<string> _ticks = new();
    private List<string> _codes = new();
    private Vector2[] _trace = new Vector2[SpectrumSweep.Bins];
    private Vector2[] _stems = new Vector2[SpectrumSweep.Bins * 2];

    internal void Sample(SurveyReadout survey)
    {
        _sweep.Sample(survey);
        _codes.Clear();
        foreach (var band in _sweep.Bands)
            _codes.Add(Loc.GetString($"{band.Ore}-short"));

        _ticks.Clear();
        var scale = _sweep.Scale;
        if (scale.Divisions == 0)
            return;

        for (var i = 0; i <= scale.Divisions; i++)
        {
            var grade = (i * scale.Step).ToString("0.#");
            _ticks.Add(Loc.GetString("prospecting-concentration", ("grade", grade)));
        }
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        var left = MathF.Round(50 * UIScale);
        var width = PixelWidth - left - 1;
        var baseY = PixelHeight - 32 * UIScale;
        var height = baseY - 10 * UIScale;
        if (width <= 0 || height <= 0)
            return;

        var grid = new Color(31, 56, 48);
        var tick = new Color(85, 130, 117);
        for (var i = 0; i <= 64; i++)
        {
            var x = left + MathF.Round(width * i / 64f);
            if (i % 4 == 0)
                handle.DrawLine(new Vector2(x, baseY - height), new Vector2(x, baseY), i == 0 ? tick : grid);
            var length = (i % 4 == 0 ? 7 : 3) * UIScale;
            handle.DrawLine(new Vector2(x, baseY), new Vector2(x, baseY - length), tick);
        }

        var divisions = _ticks.Count == 0 ? 8 : _sweep.Scale.Divisions;
        for (var i = 0; i <= divisions; i++)
        {
            var y = MathF.Round(baseY - height * i / divisions);
            handle.DrawLine(new Vector2(left, y), new Vector2(left + width, y), i == 0 ? tick : grid);
            if (_ticks.Count == 0)
                continue;

            handle.DrawLine(new Vector2(left - 5 * UIScale, y), new Vector2(left, y), tick);
            var size = handle.GetDimensions(_font, _ticks[i], UIScale);
            var at = new Vector2(left - 9 * UIScale - size.X, y - size.Y / 2f);
            handle.DrawString(_font, at, _ticks[i], UIScale, new Color(164, 195, 183));
        }

        if (_sweep.HasSurface)
            DrawChannel(handle, false, left, baseY, width, height);
        if (_sweep.HasBuried)
            DrawChannel(handle, true, left, baseY, width, height);

        for (var i = 0; i < _sweep.Bands.Count; i++)
        {
            var band = _sweep.Bands[i];
            if (band.Surface == 0 && band.Buried == 0)
                continue;

            var color = band.Buried == 0 ? Surface : band.Surface == 0 ? Buried : Color.White;
            var center = left + width * band.Center / (SpectrumSweep.Bins - 1);
            var size = handle.GetDimensions(_font, _codes[i], UIScale);
            var at = new Vector2(center - size.X / 2, baseY + 9 * UIScale);
            handle.DrawString(_font, at, _codes[i], UIScale, color);
        }
    }

    private void DrawChannel(DrawingHandleScreen handle, bool buried, float left, float baseY, float width, float height)
    {
        var samples = buried ? _sweep.Buried : _sweep.Surface;
        var color = buried ? Buried : Surface;
        for (var i = 0; i < samples.Length; i++)
        {
            var x = left + MathF.Round(width * i / (samples.Length - 1));
            _stems[i * 2] = new Vector2(x, baseY);
            _stems[i * 2 + 1] = _trace[i] = new Vector2(x, MathF.Round(baseY - height * samples[i]));
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.LineStrip, _trace, color.WithAlpha(0.48f));
        foreach (var band in _sweep.Bands)
        {
            if ((buried ? band.Buried : band.Surface) == 0)
                continue;

            var bin = buried ? band.BuriedBin : band.SurfaceBin;
            var half = Math.Min(12, Math.Min(bin, samples.Length - 1 - bin));
            var start = bin - half;
            var length = half * 2 + 1;
            handle.DrawPrimitives(DrawPrimitiveTopology.LineList, _stems.AsSpan(start * 2, length * 2), color.WithAlpha(0.25f));
            handle.DrawPrimitives(DrawPrimitiveTopology.LineStrip, _trace.AsSpan(start, length), color);
            var x = _trace[bin].X;
            handle.DrawLine(new Vector2(x, baseY), new Vector2(x, baseY + 7 * UIScale), color);
        }
    }
}

internal sealed class SpectrumSweep
{
    public const int Bins = 384;
    public List<Band> Bands = new();
    public float[] Surface = new float[Bins];
    public float[] Buried = new float[Bins];
    public bool HasSurface;
    public bool HasBuried;
    public SpectrumScale Scale;
    private int _seed;

    public void Sample(SurveyReadout survey)
    {
        if (_seed != survey.Asteroid.Id)
            Bands.Clear();
        _seed = survey.Asteroid.Id;
        foreach (var band in Bands)
            band.Surface = band.Buried = 0;

        HasSurface = survey.Surface.Length > 0;
        HasBuried = survey.Marks.Length > 0;
        foreach (var entry in survey.Surface)
            GetBand(entry.Ore, entry.Concentration).Surface += entry.Count;
        foreach (var mark in survey.Marks)
            GetBand(mark.Ore, mark.Concentration).Buried += mark.Veins.Length;

        var peak = 0f;
        foreach (var band in Bands)
        {
            if (band.Surface + band.Buried > 0)
                peak = MathF.Max(peak, band.Concentration);
        }
        Scale = new SpectrumScale(peak);
        if (Bands.Count == 0)
            return;

        var random = new Random(_seed);
        var stride = Bins / Bands.Count;
        var padding = Math.Min(16, stride / 2);
        for (var i = 0; i < Bands.Count; i++)
        {
            var pick = random.Next(i + 1);
            Bands[i].Center = Bands[pick].Center;
            Bands[pick].Center = i * stride + random.Next(padding, stride - padding + 1);
        }

        if (HasSurface)
            Noise(Surface, _seed);
        if (HasBuried)
            Noise(Buried, ~_seed);
        foreach (var band in Bands)
        {
            var height = Scale.Height(band.Concentration);
            if (band.Surface > 0)
                Peak(Surface, band.SurfaceBin, band.Surface, height, _seed);
            if (band.Buried > 0)
                Peak(Buried, band.BuriedBin, band.Buried, height, ~_seed);
        }
    }

    private Band GetBand(LocId ore, float concentration)
    {
        foreach (var band in Bands)
        {
            if (band.Ore != ore)
                continue;
            band.Concentration = concentration;
            return band;
        }

        var added = new Band(ore, concentration);
        Bands.Add(added);
        return added;
    }

    private static void Noise(float[] samples, int seed)
    {
        var random = new Random(seed);
        var floor = 1;
        for (var i = 0; i < samples.Length; i++)
        {
            floor = Math.Clamp(floor + random.Next(-1, 2), 0, 3);
            samples[i] = (floor + random.Next(4) + (random.Next(22) == 0 ? random.Next(2, 6) : 0)) / 160f;
        }
    }

    private static void Peak(float[] samples, int bin, int count, float height, int seed)
    {
        var noise = new Random(seed + bin);
        var peaks = noise.Next(4, 8) + Math.Min(6, count);
        for (var p = 0; p < peaks; p++)
        {
            var center = bin + (p == 0 ? 0 : noise.Next(-8, 9));
            var top = p == 0 ? height : height * noise.Next(2, 13) / 16;
            var width = noise.Next(2, 6);
            for (var dx = 1 - width; dx < width; dx++)
            {
                var i = center + dx;
                if ((uint)i >= samples.Length)
                    continue;
                var strength = dx == 0 ? top : top * (width - Math.Abs(dx)) * noise.Next(4, 16) / (16 * width);
                samples[i] = MathF.Max(samples[i], strength);
            }
        }
        samples[bin] = height;
    }

    internal sealed class Band(LocId ore, float concentration)
    {
        public LocId Ore = ore;
        public float Concentration = concentration;
        public int Surface;
        public int Buried;
        public int Center;
        public int SurfaceBin => Center - 2;
        public int BuriedBin => Center + 2;
    }
}

internal struct SpectrumScale
{
    public float Step;
    public int Divisions;

    public SpectrumScale(float peak)
    {
        const float headroom = 1.05f;
        var percent = MathF.Min(1f, peak * headroom) * 100f;
        Step = percent switch
        {
            <= 0.8f => 0.1f,
            <= 1.6f => 0.2f,
            <= 4f => 0.5f,
            <= 8f => 1f,
            <= 16f => 2f,
            <= 40f => 5f,
            <= 80f => 10f,
            _ => 20f,
        };
        Divisions = (int) MathF.Ceiling(percent / Step);
    }

    public float Height(float concentration) => Divisions == 0 ? 0 : concentration * 100f / (Step * Divisions);
}
