namespace Content.Shared._Mono.Ships.Components.Hullmods;

[RegisterComponent]
public sealed partial class ShipRadarEmissionReductionGridComponent : Component
{
    ///<summary>
    /// The coefficient by which this component reduces a grid's radar emissions. Should be 0.5f (50%) for when this is applied as a hullmod to shuttles.
    /// </summary>
    [DataField]
    public float ReductionCoefficient = 0.5f;
}
