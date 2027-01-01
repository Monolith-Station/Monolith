using System.Numerics;
using Content.Shared._Mono.Sensors;

namespace Content.Server._Mono.Sensors;

public sealed partial class RadarCountermeasureSystem : EntitySystem
{
    [Dependency] private SharedTransformSystem _xform = default!;

    internal record struct ChaffArc(Angle Bearing, float HalfAngle, float Strength, float RangeFalloff)
    {
        public float Attenuation(Angle bearing)
        {
            var delta = Math.Abs(Angle.ShortestDistance(bearing, Bearing).Theta);
            if (delta > HalfAngle)
                return 0f;

            var edge = 1f - (float)(delta / HalfAngle);
            return Strength * edge * RangeFalloff;
        }
    }

    internal static ChaffArc? GetArc(Vector2 toCm, RadarCountermeasureComponent cm)
    {
        var dist = toCm.Length();
        if (dist < 0.01f || dist > cm.MaxEffectRange)
            return null;

        var halfAngle = MathHelper.DegreesToRadians(
            MathF.Max(cm.MinHalfAngleDegrees, MathHelper.RadiansToDegrees(MathF.Atan2(cm.Radius, dist))));
        var rangeFalloff = 1f - Math.Clamp(dist / cm.MaxEffectRange, 0f, 1f);
        return new ChaffArc(toCm.ToWorldAngle(), halfAngle, cm.Strength, rangeFalloff);
    }

    internal static float ApplyResistance(float worstAttenuation, float chaffResistance)
    {
        var resisted = worstAttenuation * (1f - Math.Clamp(chaffResistance, 0f, 1f));
        return Math.Clamp(1f - resisted, 0f, 1f);
    }

    public float GetActiveRadarMultiplier(EntityUid radarUid, Angle radarWorldBearing, float chaffResistance)
    {
        if (!TryComp(radarUid, out TransformComponent? radarXform))
            return 1f;

        var radarPos = _xform.GetWorldPosition(radarXform);
        var worstAttenuation = 0f;

        var q = EntityQueryEnumerator<RadarCountermeasureComponent, TransformComponent>();
        while (q.MoveNext(out _, out var cm, out var xform))
        {
            if (!cm.Active || xform.MapID != radarXform.MapID)
                continue;

            if (GetArc(_xform.GetWorldPosition(xform) - radarPos, cm) is not { } arc)
                continue;

            var att = arc.Attenuation(radarWorldBearing);
            if (att > worstAttenuation)
                worstAttenuation = att;
        }

        return ApplyResistance(worstAttenuation, chaffResistance);
    }

    public List<ChaffInterferenceArcDto> BuildInterferenceArcs(
        EntityUid radarUid,
        float chaffResistance,
        int maxArcs = 64)
    {
        var result = new List<ChaffInterferenceArcDto>(maxArcs);
        if (!TryComp(radarUid, out TransformComponent? radarXform))
            return result;

        var radarPos = _xform.GetWorldPosition(radarUid);
        var resistMul = 1f - Math.Clamp(chaffResistance, 0f, 1f);

        var q = EntityQueryEnumerator<RadarCountermeasureComponent, TransformComponent>();
        while (q.MoveNext(out _, out var cm, out var xform))
        {
            if (!cm.Active || xform.MapID != radarXform.MapID)
                continue;

            var cmPos = _xform.GetWorldPosition(xform);
            var toCm = cmPos - radarPos;
            var dist = toCm.Length();
            if (dist < 0.01f || dist > cm.MaxEffectRange)
                continue;

            var halfAngleDeg = MathF.Max(
                cm.MinHalfAngleDegrees,
                MathHelper.RadiansToDegrees(MathF.Atan2(cm.Radius, dist)));

            var rangeFalloff = 1f - Math.Clamp(dist / cm.MaxEffectRange, 0f, 1f);
            var intensity = Math.Clamp(cm.Strength * rangeFalloff * resistMul, 0f, 1f);
            if (intensity < 0.05f)
                continue;

            result.Add(new ChaffInterferenceArcDto
            {
                CenterDegrees = (float)toCm.ToWorldAngle().Degrees - 90,
                WidthDegrees = halfAngleDeg * 2f,
                Intensity = intensity,
            });

            if (result.Count >= maxArcs)
                break;
        }

        return result;
    }
}
