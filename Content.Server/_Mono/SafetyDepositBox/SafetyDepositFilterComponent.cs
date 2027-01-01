using Content.Shared.Chemistry.Reagent;
using Content.Shared.Whitelist;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.SafetyDepositBox;

[RegisterComponent]
public sealed partial class SafetyDepositFilterComponent : Component
{
    /// <summary>Restrictions applied to every entity saved with an item.</summary>
    [DataField(required: true)]
    public EntityWhitelist Restricted = new();

    /// <summary>Maximum combined turn-in payout per occupied inventory tile, including contents.</summary>
    [DataField(required: true)]
    public double MaxPayoutPerTile;

    /// <summary>Reagents that can't be deposited in any quantity.</summary>
    [DataField(required: true)]
    public HashSet<ProtoId<ReagentPrototype>> Reagents = new();

    /// <summary>Reagent effect names as written after !type: in reagent definitions.</summary>
    [DataField]
    public HashSet<string> ReagentEffects = new();

    /// <summary>Maximum depth of the saved entity tree below an item.</summary>
    [DataField(required: true)]
    public int MaxDepth;

    /// <summary>Maximum number of entities saved with one item, including the item itself.</summary>
    [DataField(required: true)]
    public int MaxEntities;
}
