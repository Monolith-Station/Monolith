using System.Numerics;
using Content.Shared.Physics;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Goobstation.Weapons.SmartGun;

/// <summary>
/// Mono - Activates a laser pointer when wielding an item if the sight is switched on.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class LaserPointerComponent : Component
{
    // Mono Start
    [DataField, AutoNetworkedField]
    public bool Enabled = true;

    [AutoNetworkedField]
    public EntityUid? Attachment;
    // Mono End

    [DataField]
    public SoundSpecifier? Sound = new SoundPathSpecifier("/Audio/_Goobstation/Weapons/Effects/laserpointer.ogg");

    [DataField(customTypeSerializer: typeof(FlagSerializer<CollisionMask>))]
    public int CollisionMask = (int) CollisionGroup.Opaque; // Mono - change to opaque; its a laser

    // Mono Start
    [DataField, AutoNetworkedField]
    public Color TargetedColor = Color.Green;

    [DataField, AutoNetworkedField]
    public Color DefaultColor = Color.Red;
    // Mono End

    [ViewVariables]
    public TimeSpan LastNetworkEventTime = TimeSpan.Zero;

    [DataField]
    public TimeSpan MaxDelayBetweenNetworkEvents = TimeSpan.FromSeconds(0.5);
}
