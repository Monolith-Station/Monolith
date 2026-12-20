using Robust.Shared.Audio;

namespace Content.Server._Mono.SlotMachine;

[RegisterComponent]
public sealed partial class SpinningSlotMachineComponent : Component
{
    public TimeSpan EndsAt;
    public SoundSpecifier? ResultSound;
}
