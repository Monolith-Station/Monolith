namespace Content.Shared._Mono.Sector.Persistence;

/// <summary>
/// Marks a POI for cross-round persistence of non-map data (cargo, balance, controller, stored hulls, etc.), and also normal map data.
/// </summary>
[RegisterComponent]
public sealed partial class PersistentPoiComponent : Component
{
    /// <summary>
    /// Stable key used to load and save this POI's persistent state. Must be unique per permanent POI.
    /// </summary>
    [DataField(required: true)]
    [ViewVariables(VVAccess.ReadWrite)]
    public string PersistenceKey { get; set; } = string.Empty;

    [DataField]
    public bool PersistGrid;

    [DataField]
    public string LayoutVersion = "1";
}
