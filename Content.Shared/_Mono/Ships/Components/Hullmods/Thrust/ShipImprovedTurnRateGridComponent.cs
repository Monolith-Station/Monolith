namespace Content.Shared._Mono.Ships.Components.Hullmods;

[RegisterComponent]
public sealed partial class ShipImprovedTurnRateGridComponent : Component
{
    ///<summary>
    /// The coefficient by which this component multiplies the turn rate of a shuttle. Should be 1.25f (25% faster) by default if applied as a hullmod to a shipyard shuttle.
    /// </summary>
    [DataField]
    public float TurnCoefficient = 1.25f;
}
