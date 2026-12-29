namespace Content.Server._Mono.Grid;

[RegisterComponent]
public sealed partial class GridExplosionResistanceComponent : Component
{
    /// <summary>Multiplier on blast intensity when rolling to break floor tiles.</summary>
    [DataField(required: true)]
    public float TileBreakScale = 1f;
}
