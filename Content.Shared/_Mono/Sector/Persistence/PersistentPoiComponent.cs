using Content.Shared.Maps;
using Robust.Shared.Prototypes;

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

    /// <summary>
    /// The saved state was applied this round or the initial lookup confirmed there was no record.
    /// </summary>
    public bool ReadyToSave;

    [DataField]
    public bool PersistGrid;

    [DataField]
    public string LayoutVersion = "1";

    /// <summary>
    /// Migration to use if a tile fails to load
    /// </summary>
    [DataField]
    public ProtoId<ContentTileDefinition> FallbackTile = "Plating";
}
