using System.Numerics;
using Robust.Client.Graphics;

namespace Content.Client._CE.Planets.Shields;

internal sealed class CEShieldStartupVisuals
{
    public required Color EnergyColor { get; init; }
    public required float FlowSpeed { get; init; }
    public required float BurstSeconds { get; init; }
    public required float EndSeconds { get; init; }
    public required float BurstRadius { get; init; }
    public required float EndRadius { get; init; }

    public required float ShockwaveSeconds { get; init; }
    public required float ShockwaveRadius { get; init; }

    public required float MoteRange { get; init; }
    public required float MoteStartSpeed { get; init; }
    public required float MoteEndSpeed { get; init; }
    public required CEShieldMoteCurve MoteSpeedCurve { get; init; }
    public required float MoteSpeedVariance { get; init; }
    public required int MoteStartCount { get; init; }
    public required int MoteEndCount { get; init; }
    public required CEShieldMoteCurve MoteCountCurve { get; init; }
    public required float MoteCountRoughness { get; init; }

    public CEShieldStartupTimeline GetTimeline() =>
        CEShieldStartupTimeline.From(BurstSeconds, EndSeconds, MoteStartCount, MoteEndCount, MoteEndSpeed);

    public void ApplyMotes(ShaderInstance shader, CEShieldStartupTimeline timeline, float time)
    {
        shader.SetParameter("MOTE_TIME", time);
        shader.SetParameter("MOTE_SPEEDS", new Vector2(
            CEShieldStartupTimeline.ClampMoteSpeed(MoteStartSpeed),
            CEShieldStartupTimeline.ClampMoteSpeed(MoteEndSpeed)));
        shader.SetParameter("MOTE_SPEED_CURVE", (float) MoteSpeedCurve);
        shader.SetParameter("MOTE_SPEED_VARIANCE", Math.Max(0f, MoteSpeedVariance));
        shader.SetParameter("MOTE_COUNTS", timeline.MotesVisible(time)
            ? new Vector2(Math.Clamp(MoteStartCount, 0, 256), Math.Clamp(MoteEndCount, 0, 256))
            : Vector2.Zero);
        shader.SetParameter("MOTE_COUNT_CURVE", (float) MoteCountCurve);
        shader.SetParameter("MOTE_COUNT_ROUGHNESS", Math.Clamp(MoteCountRoughness, 0f, 1f));
        shader.SetParameter("MOTE_START", timeline.Burst);
        shader.SetParameter("MOTE_END", timeline.End);
        shader.SetParameter("MOTE_RANGE", Math.Max(0.01f, MoteRange));
    }
}

internal enum CEShieldMoteCurve : byte
{
    Linear,
    EaseIn,
    EaseOut,
    SmoothStep,
}
