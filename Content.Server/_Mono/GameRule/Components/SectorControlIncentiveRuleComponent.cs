using Content.Shared._Mono.Company;
using Content.Shared._Mono.Store;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.GameRule.Components;

/// <summary>
/// Gives currency injections if specific companies own PoIs within the sector.
/// </summary>
[RegisterComponent]
public sealed partial class SectorControlIncentiveRuleComponent : Component
{
    /// <summary>
    /// The injection given per PoI controlled by a given company.
    /// </summary>
    [DataField]
    public Dictionary<ProtoId<CompanyPrototype>, CurrencyInjection> Injections = new();

    /// <summary>
    /// How often to give the injections.
    /// </summary>
    [DataField]
    public TimeSpan Interval = TimeSpan.FromMinutes(15);

    [DataField]
    public TimeSpan LastUpdate = TimeSpan.Zero;
}