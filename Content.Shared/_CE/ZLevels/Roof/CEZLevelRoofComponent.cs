/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using Robust.Shared.GameStates;

namespace Content.Shared._CE.ZLevels.Roof;

/// <summary>
/// Marks a mapGrid entity (supports both planetmap + grids) for automatic roof management driven by tile changes in the Z-level system.
/// Systems use this marker to add, update, or remove roof tiles when the underlying tiles change.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class CEZLevelRoofComponent : Component
{
    /// <summary>
    /// Mono - The map files contain old auto-generated roofs instead of authored roof flags.
    /// </summary>
    [DataField(serverOnly: true)]
    public bool BakedRoofs;
}
