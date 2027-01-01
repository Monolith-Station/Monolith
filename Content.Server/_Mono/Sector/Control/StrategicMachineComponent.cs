namespace Content.Server._Mono.Sector.Control;

[RegisterComponent]
public sealed partial class StrategicMachineComponent : Component
{
    [DataField] public EntityUid Grid;
    [DataField] public bool MenuOnly;
    [DataField] public string? Company;
}
