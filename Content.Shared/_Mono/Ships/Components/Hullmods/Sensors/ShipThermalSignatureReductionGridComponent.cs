namespace Content.Shared._Mono.Ships.Components.Hullmods;

[RegisterComponent]
public sealed partial class ShipThermalSignatureReductionGridComponent : Component
{
    ///<summary>
    /// The coefficient by which this component reduces a grid's thermal signature. Should be 0.5f (50%) for when this is applied as a hullmod to shuttles.
    /// </summary>
    [DataField]
    public float ReductionCoefficient = 0.5f;
}
