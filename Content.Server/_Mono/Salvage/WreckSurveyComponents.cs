using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Salvage;

[RegisterComponent]
public sealed partial class WreckSurveyTerminalComponent : Component;

[RegisterComponent]
public sealed partial class WreckSurveyRecorderComponent : Component
{
    [DataField] public float Charge;
}

[RegisterComponent, UnsavedComponent]
public sealed partial class WreckSurveyRecordComponent : Component
{
    public EntityUid Original;
    public int Reward;
    public string Hull = string.Empty;
    public LocId Log;
    public bool Redeeming;
}
