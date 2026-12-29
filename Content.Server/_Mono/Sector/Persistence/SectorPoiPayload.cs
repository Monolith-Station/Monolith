using System.Text.Json;
using System.Text.Json.Serialization;
using Content.Server._Mono.Sector.Drydock;
using Content.Server._Mono.SlotMachine;
using Content.Shared._Mono.Sector.Drydock;

namespace Content.Server._Mono.Sector.Persistence;

public sealed class SectorPoiPayload
{
    public const int CurrentVersion = 2;

    [JsonPropertyName("pools")]
    public Dictionary<string, int> Pools { get; set; } = new();

    [JsonPropertyName("resourcePrices")]
    public Dictionary<string, int> ResourcePrices { get; set; } = new();

    [JsonPropertyName("controlSeconds"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, double>? ControlSeconds { get; set; }

    [JsonPropertyName("stationUpgrades"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? StationUpgrades { get; set; }

    [JsonPropertyName("busStop"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? BusStopOverride { get; set; }

    [JsonPropertyName("defenses")]
    public List<string> Defenses { get; set; } = [];

    [JsonPropertyName("disabledShopOffers")]
    public List<string> DisabledShopOffers { get; set; } = [];

    [JsonPropertyName("shopPrices"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? ShopPrices { get; set; }

    [JsonPropertyName("drydockExtraCompanies")]
    public List<string> DrydockExtraCompanies { get; set; } = [];

    [JsonPropertyName("drydockAuthorizedCompanies")]
    public List<string> DrydockAuthorizedCompanies { get; set; } = [];

    [JsonPropertyName("materials")]
    public Dictionary<string, int> Materials { get; set; } = new();

    [JsonPropertyName("companyGuns")]
    public Dictionary<string, int> CompanyGuns { get; set; } = new();

    [JsonPropertyName("personalGuns")]
    public Dictionary<string, Dictionary<string, int>> PersonalGuns { get; set; } = new();

    [JsonInclude, JsonPropertyName("loadingStockV1"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(LoadingConverter<LoadingStock>))]
    internal LoadingStock? LoadingStockV1 { get; set; }

    private CasinoHouseSnapshot? _casinoV1;

    [JsonPropertyName("casinoV1"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(LoadingConverter<CasinoHouseSnapshot>))]
    public CasinoHouseSnapshot? CasinoV1
    {
        get => _casinoV1;
        init
        {
            if (_casinoV1 != null)
                throw new JsonException("Duplicate POI casino balance.");
            _casinoV1 = value;
        }
    }

    [JsonPropertyName("hulls")]
    public List<SectorPoiHullPayload> Hulls { get; set; } = [];

    [JsonPropertyName("layoutVersion")]
    public string? LayoutVersion { get; set; }

    [JsonPropertyName("gridYaml")]
    public string? GridYaml { get; set; }

    [JsonInclude, JsonPropertyName("reactorsV1"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(LoadingConverter<List<MachineState>>))]
    internal List<MachineState>? ReactorsV1 { get; set; }
}

public sealed class SectorPoiHullPayload
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("vessel")]
    public string Vessel { get; set; } = string.Empty;

    [JsonPropertyName("customName")]
    public string CustomName { get; set; } = string.Empty;

    [JsonPropertyName("repairProgress")]
    public float RepairProgress { get; set; } = 1f;

    [JsonPropertyName("durability")]
    public float Durability { get; set; } = 1f;

    [JsonPropertyName("partsCostFull")]
    public int PartsCostFull { get; set; }

    [JsonPropertyName("partsSpent")]
    public float PartsSpent { get; set; }

    [JsonPropertyName("ownerCkey")]
    public string? OwnerCkey { get; set; }

    [JsonPropertyName("personal")]
    public bool Personal { get; set; }

    [JsonPropertyName("depositorCompany")]
    public string? DepositorCompany { get; set; }

    [JsonPropertyName("security")]
    [JsonConverter(typeof(JsonStringEnumConverter<DrydockSecurity>))]
    public DrydockSecurity Security { get; set; }

    [JsonPropertyName("roundsStored")]
    public int RoundsStored { get; set; }

    [JsonPropertyName("accruedUpkeepParts")]
    public int AccruedUpkeepParts { get; set; }

    [JsonInclude, JsonPropertyName("loadingV1"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(LoadingConverter<HullLoading>))]
    internal HullLoading? LoadingV1 { get; set; }

    [JsonPropertyName("hardpoints")]
    public List<StoredHardpoint>? Hardpoints { get; set; }

    [JsonPropertyName("partsBaseline")]
    public int PartsBaseline { get; set; }
}
