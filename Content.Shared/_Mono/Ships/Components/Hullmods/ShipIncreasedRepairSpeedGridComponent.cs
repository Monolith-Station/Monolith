namespace Content.Shared._Mono.Ships.Components.Hullmods;

using Robust.Shared.GameStates;


[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ShipIncreasedRepairSpeedGridComponent : Component
{
    ///<summary>
    /// The coefficient by which this component multiplies the "delay" of a Ship Repair doafter, should be 0.25f (4 times faster) by default if applied as a hullmod to a shipyard shuttle.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float DelayCoefficient = 0.25f;
}
