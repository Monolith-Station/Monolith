using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Salvage;

[RegisterComponent, UnsavedComponent]
public sealed partial class WreckSurveyStationComponent : Component
{
    [DataField(required: true)] public EntProtoId Terminal;
    [DataField(required: true)] public Vector2i Tile;
    public EntityUid? Console;
}

[RegisterComponent]
public sealed partial class WreckSurveyTerminalComponent : Component
{
    [DataField(required: true)] public float Range;
}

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
