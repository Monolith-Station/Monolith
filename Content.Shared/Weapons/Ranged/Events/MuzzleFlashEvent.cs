using Robust.Shared.Serialization;

namespace Content.Shared.Weapons.Ranged.Events;

/// <summary>
/// Raised whenever a muzzle flash client-side entity needs to be spawned.
/// </summary>
[Serializable, NetSerializable]
public sealed class MuzzleFlashEvent : EntityEventArgs
{
    public NetEntity Uid;
    public string Prototype;

    public Angle Angle;

    // Mono Start
    public byte InfantryStyle;

    public MuzzleFlashEvent(NetEntity uid, string prototype, Angle angle, byte infantryStyle = 0)
    {
        Uid = uid;
        Prototype = prototype;
        Angle = angle;
        InfantryStyle = infantryStyle;
    }
    // Mono End
}
