namespace Content.Client.SurveillanceCamera;

[RegisterComponent]
public sealed partial class ActiveSurveillanceCameraMonitorVisualsComponent : Component
{
    // Mono Start
    public const float SwitchDuration = 10f;
    public float TimeLeft = SwitchDuration;
    // Mono End

    public Action? OnFinish;
}
