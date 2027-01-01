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

    private void ValidateLoading(string key, SectorPoiPayload payload)
    {
        var resets = 0;
        var ids = new HashSet<string>();
        foreach (var hull in payload.Hulls)
        {
            if (!string.IsNullOrWhiteSpace(hull.Id) && !ids.Add(hull.Id))
                throw new JsonException("Duplicate stored hull.");
            if (hull.LoadingV1 is not { } load)
                continue;
            if (string.IsNullOrWhiteSpace(hull.Id) || hull.Personal && string.IsNullOrWhiteSpace(hull.OwnerCkey) ||
                !_prototypes.HasIndex<VesselPrototype>(hull.Vessel) || hull.Hardpoints == null ||
                !RestoreHardpoints(hull.Hardpoints).SequenceEqual(hull.Hardpoints))
                throw new JsonException("Invalid stored hull contents.");
            if (_loadingDock.ValidLoading(load, hull.Hardpoints))
                continue;

            var arms = load.Arms.Select(ResetArm).ToList();
            var recovered = new HullLoading(arms, load.Engineering);
            if (!_loadingDock.ValidLoading(recovered, hull.Hardpoints))
                throw new JsonException("Invalid stored hull contents.");
            hull.LoadingV1 = recovered;
        }

        if (payload.LoadingStockV1 is { } stock)
        {
            var owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (payload.PersonalGuns.Keys.Any(owner => !owners.Add(owner)))
                throw new JsonException("Invalid drydock stock.");
            var company = stock.Company == null ? null : RecoverRack(stock.Company, payload.CompanyGuns);
            Dictionary<string, LoadingRack>? personal = null;
            owners.Clear();
            foreach (var (owner, rack) in stock.Personal)
            {
                if (string.IsNullOrWhiteSpace(owner) || !owners.Add(owner) || rack == null)
                    throw new JsonException("Invalid personal drydock stock.");
                var recovered = RecoverRack(rack, payload.PersonalGuns.GetValueOrDefault(owner) ?? new());
                if (!ReferenceEquals(recovered, rack))
                    (personal ??= new(stock.Personal))[owner] = recovered;
            }
            if (!ReferenceEquals(company, stock.Company) || personal != null)
                payload.LoadingStockV1 = new LoadingStock(company, personal ?? stock.Personal);
        }

        if (resets != 0)
            Log.Warning($"POI '{key}': reset {resets} incompatible drydock armament entries to prototype ammo defaults.");

        LoadItem ResetItem(LoadItem item)
        {
            var reset = _loadingDock.ResetInvalidPersistedArmItem(item);
            if (!ReferenceEquals(item, reset))
                resets++;
            return reset;
        }

        ArmState ResetArm(ArmState arm)
        {
            if (arm?.Item is not { } item)
                return arm!;

            var reset = ResetItem(item);
            return ReferenceEquals(item, reset) ? arm : arm with { Item = reset };
        }

        LoadingRack RecoverRack(LoadingRack rack, Dictionary<string, int> counts)
        {
            if (_loadingDock.ValidRack(rack, counts))
                return rack;

            var recovered = new LoadingRack(rack.Guns.Select(ResetItem).ToList(), rack.Ammo.Select(ResetItem).ToList(), rack.Supplies);
            if (!_loadingDock.ValidRack(recovered, counts))
                throw new JsonException("Invalid drydock stock.");
            return recovered;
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
