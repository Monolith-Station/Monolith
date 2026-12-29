using Robust.Shared.Audio;
using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Sensors;

[RegisterComponent, NetworkedComponent]
public sealed partial class ConsoleRadarLockToneComponent : Component
{
    [DataField]
    public SoundSpecifier? LockAcquiredSound;

    [DataField]
    public SoundSpecifier? MissileTone;

    [DataField]
    public TimeSpan Cooldown = TimeSpan.FromSeconds(3);
}
