using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Content.Server._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._NF.Shipyard.Prototypes;

namespace Content.Server._Mono.Sector.Persistence;

internal sealed class LoadingConverter<T> : JsonConverter<T> where T : class
{
    private static JsonSerializerOptions _options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 20,
    };

    public override bool HandleNull => true;

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => JsonSerializer.Deserialize<T>(ref reader, _options) ?? throw new JsonException("Missing drydock contents.");

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        => JsonSerializer.Serialize(writer, value, _options);
}

public sealed partial class SectorPoiPersistenceSystem
{
    [Dependency] private DrydockSystem _loadingDock = default!;

    private void ValidateLoading(SectorPoiPayload payload)
    {
        var ids = new HashSet<string>();
        foreach (var hull in payload.Hulls)
        {
            if (!string.IsNullOrWhiteSpace(hull.Id) && !ids.Add(hull.Id))
                throw new JsonException("Duplicate stored hull.");
            if (hull.LoadingV1 is not { } load)
                continue;
            if (string.IsNullOrWhiteSpace(hull.Id) || hull.Personal && string.IsNullOrWhiteSpace(hull.OwnerCkey) ||
                !_prototypes.HasIndex<VesselPrototype>(hull.Vessel) || hull.Hardpoints == null ||
                !RestoreHardpoints(hull.Hardpoints).SequenceEqual(hull.Hardpoints) ||
                !_loadingDock.ValidLoading(load, hull.Hardpoints))
                throw new JsonException("Invalid stored hull contents.");
        }

        if (payload.LoadingStockV1 is not { } stock)
            return;
        var owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (stock.Company != null && !_loadingDock.ValidRack(stock.Company, payload.CompanyGuns) ||
            payload.PersonalGuns.Keys.Any(key => !owners.Add(key)))
            throw new JsonException("Invalid drydock stock.");
        owners.Clear();
        foreach (var (owner, rack) in stock.Personal)
        {
            if (string.IsNullOrWhiteSpace(owner) || !owners.Add(owner) || rack == null ||
                !_loadingDock.ValidRack(rack, payload.PersonalGuns.GetValueOrDefault(owner) ?? new()))
                throw new JsonException("Invalid personal drydock stock.");
        }
    }

    private void RestoreLoadingStock(DrydockComponent dock, LoadingStock? stock)
    {
        if (stock == null)
            return;
        if (stock.Company != null)
            _loadingDock.SetRack(dock.CompanyGuns, stock.Company);
        foreach (var (owner, rack) in stock.Personal)
        {
            if (!dock.PersonalGuns.TryGetValue(owner, out var counts))
                dock.PersonalGuns[owner] = counts = new();
            _loadingDock.SetRack(counts, rack);
        }
    }

    private LoadingStock? CaptureLoadingStock(DrydockComponent dock)
    {
        LoadingRack? Snapshot(Dictionary<string, int> counts)
        {
            var rack = _loadingDock.GetRack(counts);
            return rack == null || rack.Guns.Count == 0 && rack.SupplyCount == 0 ? null : rack;
        }

        var company = Snapshot(dock.CompanyGuns);
        var personal = new Dictionary<string, LoadingRack>();
        foreach (var (owner, counts) in dock.PersonalGuns)
        {
            if (Snapshot(counts) is { } rack)
                personal.Add(owner, rack);
        }
        return company == null && personal.Count == 0 ? null : new LoadingStock(company, personal);
    }
}
