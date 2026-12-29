namespace Content.Shared._Mono.Ships.Components.Hullmods;

[RegisterComponent]
public sealed partial class ShipImprovedShieldPerformanceGridComponent : Component
{
    ///<summary>
    /// The coefficient by which this component multiplies the damage a shield takes. Should be 0.8 (20% damage reduction) by default if applied as a normal hullmod to a shuttle.
    /// </summary>
    [DataField]
    public float ReductionCoefficient = 0.8f;
}
