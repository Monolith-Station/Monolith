using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Datums;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Mono.Sector.Components;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class StrategicOutpostComponent : Component
{
    [DataField, AutoNetworkedField]
    public ProtoId<CompanyPrototype>? Owner;

    [DataField, AutoNetworkedField]
    public SectorControl Control = SectorControl.Unclaimed;

    [DataField, AutoNetworkedField]
    public int SectorRadius = 2;

    public Guid RenameQuote;
    public uint StockAccessRevision;
    public uint ControlRevision;
    public uint OwnershipRevision;
    public TimeSpan ControlSince;
    public Dictionary<string, double> ControlSeconds = new();
    public Dictionary<string, int> StationUpgrades = new();

    [DataField, AutoNetworkedField]
    public Dictionary<StrategicResource, int> Pools = new();

    [DataField, AutoNetworkedField]
    public float ClaimDuration = 60f;

    [DataField, AutoNetworkedField]
    public float ClaimProgress;

    [DataField, AutoNetworkedField]
    public ProtoId<CompanyPrototype>? ClaimingCompany;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan? ClaimStart;

    [DataField, AutoNetworkedField]
    public bool Relinquishing;

    public StrategicCapture? Capture;
    public List<StrategicInterlock> Defenses = [];

    [DataField, AutoNetworkedField]
    public bool BuyEnabled = true;

    [DataField, AutoNetworkedField]
    public bool SellEnabled = true;

    [DataField, AutoNetworkedField]
    public Dictionary<StrategicResource, int> ResourcePrices = new()
    {
        { StrategicResource.Fuel, 300 },
        { StrategicResource.Munitions, 300 },
        { StrategicResource.Parts, 300 },
    };

    [DataField, AutoNetworkedField]
    public List<ProtoId<Prototypes.StrategicShopOfferPrototype>> ShopOffers = [];

    [DataField, AutoNetworkedField]
    public HashSet<ProtoId<Prototypes.StrategicShopOfferPrototype>> DisabledShopOffers = [];

    public Dictionary<ProtoId<Prototypes.StrategicShopOfferPrototype>, int> ShopPrices = new();

    [DataField]
    public List<ProtoId<Drydock.DrydockLoadingListPrototype>> LoadingLists = [];

    [DataField]
    public HashSet<ProtoId<Drydock.DrydockLoadingOfferPrototype>> DisabledLoadingOffers = [];

    [DataField, AutoNetworkedField]
    public List<ProtoId<CompanyPrototype>> DrydockExtraCompanies = [];

    [DataField, AutoNetworkedField]
    public int Balance;

    [DataField, AutoNetworkedField]
    public int PassiveIncome;

    [DataField, AutoNetworkedField]
    public float PassiveIncomeInterval = 60f;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan NextPassiveIncome;

    [DataField, AutoNetworkedField]
    public float IoInterval = 60f;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField]
    public TimeSpan NextIoTick;

    // Only runs when all input requirements are met
    [DataField, AutoNetworkedField]
    public Dictionary<StrategicResource, int> IoInputs = new();

    [DataField, AutoNetworkedField]
    public Dictionary<StrategicResource, int> IoOutputs = new();

    // Always runs
    [DataField, AutoNetworkedField]
    public Dictionary<StrategicResource, int> PoolUpkeep = new();
}

public sealed class StrategicCapture
{
    public required EntityUid Operator;
    public required EntityUid Terminal;
    public required TimeSpan Duration;
    public int Cleared;
    public StrategicChallenge? Challenge;
    public bool ChallengeSent;
    public TimeSpan Deadline;
}
