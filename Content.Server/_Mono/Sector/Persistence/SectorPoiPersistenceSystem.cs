using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.CCVar;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorPoiPersistenceSystem : EntitySystem
{
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private ITaskManager _tasks = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private Task _saves = Task.CompletedTask;
    private Task<Dictionary<string, SectorPersistentPoi>?>? _loading;
    private Dictionary<string, SectorPoiPayload> _payloads = new();
    private HashSet<string> _skipSave = new();
    private bool _inRound;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        RespectNullableAnnotations = true,
    };

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PersistentPoiComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<LoadingMapsEvent>(_ =>
        {
            _skipSave.Clear();
            _payloads.Clear();
            _loading = LoadAsync(ServerId);
        });
        SubscribeLocalEvent<GameRunLevelChangedEvent>(OnRunLevelChanged);
    }

    private string ServerId => _cfg.GetCVar(CCVars.ServerId);

    private async Task<Dictionary<string, SectorPersistentPoi>?> LoadAsync(string serverId)
    {
        try
        {
            await _saves;
            var rows = await _db.GetSectorPersistentPoisAsync(serverId);
            return rows.ToDictionary(row => row.PersistenceKey);
        }
        catch (Exception e)
        {
            Log.Error($"Failed to read POIs for '{serverId}'. Existing saves will be preserved: {e}");
            return null;
        }
    }

    private (SectorPersistentPoi Row, SectorPoiPayload Payload)? GetState(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || _loading == null)
            return null;

        if (!_loading.IsCompleted)
            _tasks.BlockWaitOnTask(_loading);

        if (_loading.GetAwaiter().GetResult() is not { } rows)
        {
            _skipSave.Add(key);
            return null;
        }

        if (!rows.TryGetValue(key, out var row))
            return null;

        if (_payloads.TryGetValue(key, out var payload))
            return (row, payload);

        try
        {
            if (row.DataVersion != SectorPoiPayload.CurrentVersion)
                throw new JsonException($"Unsupported POI version {row.DataVersion}.");

            payload = JsonSerializer.Deserialize<SectorPoiPayload>(row.Payload, JsonOpts)
                ?? throw new JsonException("Missing POI payload.");
            if (payload.Hulls.Any(hull => hull == null))
                throw new JsonException("Missing stored hull data.");

            _payloads.Add(key, payload);
            return (row, payload);
        }
        catch (JsonException e)
        {
            rows.Remove(key);
            _skipSave.Add(key);
            Log.Error($"Cannot read POI '{key}'. Preserving its save: {e}");
            return null;
        }
    }

    private void OnMapInit(Entity<PersistentPoiComponent> ent, ref MapInitEvent args)
    {
        if (!TryComp(ent, out StrategicOutpostComponent? outpost) || GetState(ent.Comp.PersistenceKey) is not { } state)
            return;

        var (row, payload) = state;
        outpost.Balance = row.Balance;
        outpost.BuyEnabled = row.BuyEnabled;
        outpost.SellEnabled = row.SellEnabled;
        outpost.Owner = row.OwnerCompany is { } owner && owner != "None" && _prototypes.HasIndex<CompanyPrototype>(owner)
            ? new ProtoId<CompanyPrototype>(owner)
            : (ProtoId<CompanyPrototype>?) null;
        outpost.Control = outpost.Owner == null ? SectorControl.Unclaimed : SectorControl.Controlled;
        outpost.ClaimStart = null;
        outpost.ClaimProgress = outpost.Owner == null ? 0f : 1f;
        outpost.ClaimingCompany = null;
        outpost.Relinquishing = false;

        ApplyEconomyOnly(ent, outpost, payload);
        Dirty(ent, outpost);
        Log.Info($"Loaded persistent POI state for key '{row.PersistenceKey}'.");
    }

    private void ApplyEconomyOnly(EntityUid uid, StrategicOutpostComponent outpost, SectorPoiPayload payload)
    {
        outpost.Pools = ParseResourceDict(payload.Pools);
        outpost.ResourcePrices = ParseResourceDict(payload.ResourcePrices);
        outpost.DisabledShopOffers = ParseProtoSet<Content.Shared._Mono.Sector.Prototypes.StrategicShopOfferPrototype>(payload.DisabledShopOffers);
        outpost.DrydockExtraCompanies = ParseProtoList<CompanyPrototype>(payload.DrydockExtraCompanies);

        if (TryComp(uid, out StrategicMaterialStorageComponent? mats))
        {
            mats.Materials = new Dictionary<string, int>(payload.Materials);
            Dirty(uid, mats);
        }

        if (TryComp(uid, out DrydockComponent? drydock))
        {
            drydock.AuthorizedCompanies = ParseProtoList<CompanyPrototype>(payload.DrydockAuthorizedCompanies);
            drydock.StoredHulls.Clear();

            foreach (var h in payload.Hulls)
            {
                if (string.IsNullOrWhiteSpace(h.Vessel))
                    continue;

                drydock.StoredHulls.Add(new StoredHullRecord
                {
                    Id = string.IsNullOrWhiteSpace(h.Id) ? Guid.NewGuid().ToString("N") : h.Id,
                    Vessel = new ProtoId<VesselPrototype>(h.Vessel),
                    CustomName = h.CustomName,
                    Durability = h.Durability,
                    RepairProgress = h.RepairProgress,
                    PartsCostFull = h.PartsCostFull,
                    PartsSpent = h.PartsSpent,
                    Expedite = false,
                    OwnerCkey = h.OwnerCkey,
                    Personal = h.Personal,
                    RoundsStored = h.RoundsStored + 1,
                    StoredFromPreviousRound = true,
                    AccruedUpkeepParts = h.AccruedUpkeepParts,
                    PartsBaseline = h.PartsBaseline,
                });
            }
        }
    }

    private void OnRunLevelChanged(GameRunLevelChangedEvent args)
    {
        if (args.Old == GameRunLevel.InRound)
            SaveAll();

        _inRound = args.New == GameRunLevel.InRound;
        if (_inRound)
        {
            _loading = null;
            _payloads.Clear();
        }
    }

    public void Flush()
    {
        if (_inRound)
            SaveAll();

        if (!_saves.IsCompleted)
            _tasks.BlockWaitOnTask(_saves);
    }

    private void SaveAll()
    {
        var serverId = ServerId;
        var unique = new Dictionary<string, Entity<PersistentPoiComponent, StrategicOutpostComponent>>();
        var query = AllEntityQuery<PersistentPoiComponent, StrategicOutpostComponent>();
        while (query.MoveNext(out var uid, out var poi, out var outpost))
        {
            var key = poi.PersistenceKey;
            if (string.IsNullOrWhiteSpace(key) || _skipSave.Contains(key) || TerminatingOrDeleted(uid) ||
                EntityManager.IsQueuedForDeletion(uid))
                continue;

            if (!unique.TryAdd(key, (uid, poi, outpost)))
            {
                unique.Remove(key);
                _skipSave.Add(key);
                Log.Error($"Duplicate POI key '{key}' on {ToPrettyString(uid)}. Preserving previous save.");
            }
        }

        _saves = Task.WhenAll(unique.Values.Select(site => SaveAsync(serverId, site)));
    }

    private async Task SaveAsync(string serverId, Entity<PersistentPoiComponent, StrategicOutpostComponent> site)
    {
        var (uid, poi, outpost) = site;
        var key = poi.PersistenceKey;
        try
        {
            var row = new SectorPersistentPoi
            {
                ServerId = serverId,
                PersistenceKey = key,
                OwnerCompany = outpost.Owner?.Id,
                Balance = outpost.Balance,
                BuyEnabled = outpost.BuyEnabled,
                SellEnabled = outpost.SellEnabled,
                Control = (int)outpost.Control,
                DataVersion = SectorPoiPayload.CurrentVersion,
                UpdatedAt = DateTime.UtcNow,
            };
            var payload = BuildPayload(uid, outpost);
            var snapshot = poi.PersistGrid ? CaptureGrid(uid) : null;
            payload.LayoutVersion = poi.PersistGrid ? poi.LayoutVersion : null;
            row.Payload = await Task.Run(() =>
            {
                if (snapshot != null)
                    payload.GridYaml = WriteGrid(snapshot);

                return JsonSerializer.Serialize(payload, JsonOpts);
            });

            await _db.UpsertSectorPersistentPoiAsync(row);
            Log.Info($"Saved persistent POI state for key '{key}'.");
        }
        catch (Exception e)
        {
            Log.Error($"Sector POI save failed for '{key}'. Preserving previous save: {e}");
        }
    }

    private SectorPoiPayload BuildPayload(EntityUid uid, StrategicOutpostComponent outpost)
    {
        var payload = new SectorPoiPayload
        {
            Pools = ResourceDictToString(outpost.Pools),
            ResourcePrices = ResourceDictToString(outpost.ResourcePrices),
            DisabledShopOffers = outpost.DisabledShopOffers.Select(p => p.Id).ToList(),
            DrydockExtraCompanies = outpost.DrydockExtraCompanies.Select(p => p.Id).ToList(),
        };

        if (TryComp(uid, out StrategicMaterialStorageComponent? mats))
            payload.Materials = new Dictionary<string, int>(mats.Materials);

        if (TryComp(uid, out DrydockComponent? drydock))
        {
            payload.DrydockAuthorizedCompanies = drydock.AuthorizedCompanies.Select(p => p.Id).ToList();
            foreach (var h in drydock.StoredHulls)
            {
                payload.Hulls.Add(new SectorPoiHullPayload
                {
                    Id = h.Id,
                    Vessel = h.Vessel.Id,
                    CustomName = h.CustomName,
                    Durability = h.Durability,
                    RepairProgress = h.RepairProgress,
                    PartsCostFull = h.PartsCostFull,
                    PartsSpent = h.PartsSpent,
                    OwnerCkey = h.OwnerCkey,
                    Personal = h.Personal,
                    RoundsStored = h.RoundsStored,
                    AccruedUpkeepParts = h.AccruedUpkeepParts,
                    PartsBaseline = h.PartsBaseline,
                });
            }
        }

        return payload;
    }

    private static Dictionary<StrategicResource, int> ParseResourceDict(Dictionary<string, int> src)
    {
        var dst = new Dictionary<StrategicResource, int>();
        foreach (var (k, v) in src)
        {
            if (Enum.TryParse<StrategicResource>(k, true, out var res))
                dst[res] = v;
        }

        return dst;
    }

    private static Dictionary<string, int> ResourceDictToString(Dictionary<StrategicResource, int> src)
    {
        var dst = new Dictionary<string, int>();
        foreach (var (k, v) in src)
        {
            dst[k.ToString()] = v;
        }

        return dst;
    }

    private static List<ProtoId<T>> ParseProtoList<T>(List<string> src)
        where T : class, IPrototype
    {
        var list = new List<ProtoId<T>>();
        foreach (var id in src)
        {
            if (!string.IsNullOrWhiteSpace(id))
                list.Add(new ProtoId<T>(id));
        }

        return list;
    }

    private static HashSet<ProtoId<T>> ParseProtoSet<T>(List<string> src)
        where T : class, IPrototype
    {
        var set = new HashSet<ProtoId<T>>();
        foreach (var id in src)
        {
            if (!string.IsNullOrWhiteSpace(id))
                set.Add(new ProtoId<T>(id));
        }

        return set;
    }
}
