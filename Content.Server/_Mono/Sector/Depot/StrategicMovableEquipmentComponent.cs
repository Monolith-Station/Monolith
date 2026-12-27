namespace Content.Server._Mono.Sector.Depot;

[RegisterComponent]
public sealed partial class StrategicMovableEquipmentComponent : Component
{
    /// <summary>
    /// The outpost this equipment was unbolted from, kept while it is loose.
    /// </summary>
    [DataField]
    public EntityUid? HomeGrid;
}
