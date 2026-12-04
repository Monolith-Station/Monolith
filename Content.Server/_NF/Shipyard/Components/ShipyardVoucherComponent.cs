using Content.Shared.Access;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Server._NF.Shipyard.Components;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class ShipyardVoucherComponent : Component
{
    /// <summary>
    ///  Number of redeemable ships that this voucher can still be used for. Decremented on purchase.
    /// </summary>
    [DataField]
    public uint RedemptionsLeft = 1;

    /// <summary>
    ///  If true, card will be destroyed when no redemptions are left. Checked at time of sale.
    /// </summary>
    [DataField]
    public bool DestroyOnEmpty = false;

    /// <summary>
    ///  Access tags and groups for shipyard access.
    /// </summary>
    [DataField]
    public IReadOnlyCollection<ProtoId<AccessLevelPrototype>> Access { get; private set; } = Array.Empty<ProtoId<AccessLevelPrototype>>();

    [DataField]
    public IReadOnlyCollection<ProtoId<AccessGroupPrototype>> AccessGroups { get; private set; } = Array.Empty<ProtoId<AccessGroupPrototype>>();

    // Mono
    /// <summary>
    ///  Vessels this voucher can be used for, in addition to what Access and AccessGroups would allow.
    /// </summary>
    [DataField]
    public HashSet<ProtoId<VesselPrototype>> Vessels = new();

    /// <summary>
    ///  The company name associated with this voucher. Used to transfer company information to purchased ships.
    /// </summary>
    [DataField]
    public string? CompanyName;

    /// <summary>
    ///     Mono: Delay between purchases with this voucher
    /// </summary>
    [DataField]
    public TimeSpan Cooldown = TimeSpan.FromSeconds(5);

    /// <summary>
    ///     Mono: Current purchase delay on this voucher
    /// </summary>
    [DataField, AutoPausedField]
    public TimeSpan NextBuyAt = TimeSpan.FromSeconds(0);

    /// <summary>
    ///     Mono: Whether this voucher is allowed to have its deed unassigned.
    /// </summary>
    [DataField]
    public bool CanBeUnassigned = true;

    /// <summary>
    ///     Mono: Whether we can copy deeds from this.
    /// </summary>
    [DataField]
    public bool CanCopyDeeds = true;

    /// <summary>
    ///     Mono: If we delete the voucher when we put it into Drydock.
    /// </summary>
    [DataField]
    public bool DestroyOnDeposit;
}
