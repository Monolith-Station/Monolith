using Robust.Shared.GameStates;

namespace Content.Shared._Crescent.ShipShields;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ShipShieldVisualsComponent : Component
{
    /// <summary>
    /// The color of this shield.
    /// </summary>
    [DataField, AutoNetworkedField]
    public Color ShieldColor = Color.White;

    /// Mono
    /// <summary>
    /// Defines the arc of the shield in degrees starting from the frontal point of the ship, 360f is full coverage
    /// </summary>
    [DataField, AutoNetworkedField]
    public float ShieldArc = 360f;

    /// Mono
    /// <summary>
    /// The "direction" the shield is emitting from (0f is front, 180f is back)
    /// </summary>
    [DataField, AutoNetworkedField]
    public float ShieldDirection = 0f;

    /// <summary>
    /// The extra padding of this shield.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float Padding = 50f;


    /// Mono
    /// <summary>
    /// If the shield is capable of rotating its arc
    /// </summary>
    [DataField, AutoNetworkedField]
    public bool CanRotate = false;

    /// Mono
    /// <summary>
    /// Represents how fast the shield can rotate (if CanRotate is true), in degrees per second
    /// </summary>
    [DataField, AutoNetworkedField]
    public float RotationSpeed = 10f;
}
