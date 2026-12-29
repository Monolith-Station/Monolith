using Content.Shared.Anomaly;

namespace Content.Server._Mono.Salvage;

[RegisterComponent]
public sealed partial class WreckSurveyTerminalComponent : Component;

[RegisterComponent]
public sealed partial class WreckSurveyRecorderComponent : Component
{
    [DataField] public float Charge;
}

[RegisterComponent, UnsavedComponent]
public sealed partial class WreckSurveySourceComponent : Component
{
    [DataField(required: true)] public TimeSpan ScanLifetime;
    public HashSet<AnomalousParticleType> Tested = new();
    public float? Baseline;
    public float? GrowthPulse;
}

public record struct WreckSurveyReading(float Baseline, float GrowthPulse, float Stability);

[RegisterComponent, UnsavedComponent]
public sealed partial class WreckSurveyRecordComponent : Component
{
    public EntityUid Original;
    public int Reward;
    public string Hull = string.Empty;
    public WreckSurveyReading? Reading;
    public bool Redeeming;
}
