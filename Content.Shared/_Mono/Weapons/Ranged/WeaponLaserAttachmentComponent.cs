using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Weapons.Ranged;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class WeaponLaserAttachmentComponent : Component
{
    [DataField(required: true)]
    public Color Color;

    /// <summary>
    /// Switch position saved when the sight comes off the gun.
    /// </summary>
    [DataField, AutoNetworkedField]
    public bool Enabled = true;
}
