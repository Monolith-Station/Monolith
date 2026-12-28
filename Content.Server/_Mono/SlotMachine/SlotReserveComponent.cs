namespace Content.Server._Mono.SlotMachine;

[RegisterComponent, UnsavedComponent]
public sealed partial class SlotReserveComponent : Component
{
    public EntityUid Card;
    public int Balance;
}
