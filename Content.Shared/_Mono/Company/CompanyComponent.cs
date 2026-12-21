using Content.Shared._NF.Cloning;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Company;

/// <summary>
/// Component that represents a player's affiliated company.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class CompanyComponent : Component, ITransferredByCloning
{
    /// <summary>
    /// The name of the company the player belongs to.
    /// </summary>
    [DataField, AutoNetworkedField]
    public ProtoId<CompanyPrototype> CompanyName = "None";

    /// <summary>
    /// Influence radius in sectors when this component is on a non-capturable station grid.
    /// </summary>
    [DataField(serverOnly: true)]
    public int SectorRadius = 2;

    /// <summary>
    /// Whether or not to display a grid with companyComponent on the sector strategic map
    /// </summary>
    [DataField(serverOnly: true)]
    public bool SectorHidden = false;
}
