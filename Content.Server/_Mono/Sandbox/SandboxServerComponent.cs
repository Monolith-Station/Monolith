namespace Content.Server._Mono.Sandbox;

[RegisterComponent]
public sealed partial class SandboxServerComponent : Component
{
    [DataField(required: true)] public int Capacity;
}
