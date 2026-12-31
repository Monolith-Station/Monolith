using Content.Server._Mono.Salvage;
using Content.Server.Anomaly.Components;
using Content.Shared.Anomaly;
using Content.Shared.Anomaly.Components;
using Robust.Shared.Utility;

namespace Content.Server.Anomaly;

public sealed partial class AnomalySystem
{
    private void OnSurveyPulse(Entity<WreckSurveySourceComponent> source, ref AnomalyPulseEvent args)
    {
        if (source.Comp.Baseline == null || source.Comp.GrowthPulse != null ||
            !TryComp<AnomalyComponent>(source, out var anomaly) || args.Stability <= anomaly.GrowthThreshold)
            return;

        source.Comp.GrowthPulse = args.Severity;
        RefreshScanners(source);
    }

    public void EndSurvey(EntityUid anomaly)
    {
        if (RemComp<WreckSurveySourceComponent>(anomaly))
            RefreshScanners(anomaly);
    }

    private void CaptureSurvey(AnomalyScannerComponent scanner, Entity<AnomalyComponent> anomaly)
    {
        scanner.Survey = null;
        if (!TryComp<WreckSurveySourceComponent>(anomaly, out var source))
            return;

        source.Baseline ??= anomaly.Comp.Severity;
        if (source.GrowthPulse is not { } pulse || anomaly.Comp.Stability > anomaly.Comp.GrowthThreshold ||
            anomaly.Comp.Stability < anomaly.Comp.DecayThreshold || HasComp<AnomalySupercriticalComponent>(anomaly))
            return;

        scanner.Survey = (Timing.CurTime + source.ScanLifetime,
            new WreckSurveyReading(source.Baseline.Value, pulse, anomaly.Comp.Stability));
    }

    public bool TryReadSurvey(EntityUid scanner, EntityUid source, out WreckSurveyReading? reading)
    {
        reading = null;
        if (!TryComp<AnomalyScannerComponent>(scanner, out var scan) || scan.ScannedAnomaly != source ||
            scan.Survey is not { } sample || sample.Expires < Timing.CurTime)
            return false;

        reading = sample.Reading;
        return true;
    }

    private FormattedMessage GetSurveyMessage(AnomalyScannerComponent scanner, AnomalyComponent anomaly,
        WreckSurveySourceComponent source)
    {
        var msg = new FormattedMessage();
        msg.AddMarkupOrThrow(Loc.GetString("wreck-survey-levels", ("severity", anomaly.Severity.ToString("P1")),
            ("stability", anomaly.Stability.ToString("P1")), ("low", anomaly.DecayThreshold.ToString("P0")),
            ("high", anomaly.GrowthThreshold.ToString("P0"))));
        msg.PushNewline();
        msg.PushNewline();
        AddResponse(AnomalousParticleType.Delta);
        AddResponse(AnomalousParticleType.Epsilon);
        AddResponse(AnomalousParticleType.Zeta);
        AddResponse(AnomalousParticleType.Sigma);
        msg.PushNewline();

        if (source.GrowthPulse is { } pulse)
        {
            msg.AddMarkupOrThrow(Loc.GetString("wreck-survey-pulse", ("severity", pulse.ToString("P1"))));
            msg.PushNewline();
        }

        var growing = anomaly.Stability > anomaly.GrowthThreshold;
        string status;
        if (scanner.Survey is { } sample && sample.Expires >= Timing.CurTime)
            status = "wreck-survey-stored";
        else if (anomaly.Stability < anomaly.DecayThreshold)
            status = "wreck-survey-decaying";
        else if (source.GrowthPulse == null)
            status = growing ? "wreck-survey-wait" : "wreck-survey-grow";
        else
            status = growing ? "wreck-survey-contain" : "wreck-survey-rescan";

        msg.AddMarkupOrThrow(Loc.GetString(status, ("high", anomaly.GrowthThreshold.ToString("P0"))));
        return msg;

        void AddResponse(AnomalousParticleType particle)
        {
            var response = particle == anomaly.WeakeningParticleType ? "wreck-survey-weakening" :
                !source.Tested.Contains(particle) ? "wreck-survey-untested" :
                particle == anomaly.DestabilizingParticleType ? "wreck-survey-destabilizing" : "wreck-survey-severity";
            msg.AddMarkupOrThrow(Loc.GetString(response, ("type", GetParticleLocale(particle))));
            msg.PushNewline();
        }
    }
}
