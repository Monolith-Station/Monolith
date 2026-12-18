using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.CCVar;
using Content.Shared.GameTicking;
using Robust.Shared.Configuration;
using Robust.Shared.Map.Events;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorPoiPersistenceSystem : EntitySystem
{
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PersistentPoiComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<RoundEndedEvent>(OnRoundEnded);
        SubscribeLocalEvent<BeforeEntityReadEvent>(OnBeforeEntityRead);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(_ => _oneShotPrototypes = null);
    }

    private string ServerId => _cfg.GetCVar(CCVars.ServerId);

    private void OnMapInit(Entity<PersistentPoiComponent> ent, ref MapInitEvent args)
    {
        if (string.IsNullOrWhiteSpace(ent.Comp.PersistenceKey))
            return;

        var key = ent.Comp.PersistenceKey;
        var serverId = ServerId;

        _ = LoadAsync(ent.Owner, serverId, key);
    }

    private async Task LoadAsync(EntityUid uid, string serverId, string key)
    {
        SectorPersistentPoi? row;
        try
        {
            row = await _db.GetSectorPersistentPoiAsync(serverId, key);
        }
        catch (Exception e)
        {
            Log.Error($"Sector POI load failed for {key}: {e}");
            return;
        }

        if (row == null)
            return;

        await RunOnMainThread(() => ApplyRow(uid, row));
    }

    private void ApplyRow(EntityUid uid, SectorPersistentPoi row)
    {
        if (!Exists(uid) || !TryComp(uid, out StrategicOutpostComponent? outpost))
            return;

        outpost.Balance = row.Balance;
        outpost.BuyEnabled = row.BuyEnabled;
        outpost.SellEnabled = row.SellEnabled;
        outpost.Control = (SectorControl)row.Control;

        if (string.IsNullOrWhiteSpace(row.OwnerCompany) || row.OwnerCompany == "None")
            outpost.Owner = null;
        else
            outpost.Owner = new ProtoId<CompanyPrototype>(row.OwnerCompany);

        outpost.ClaimStart = null;
        outpost.ClaimProgress = 0f;
        outpost.ClaimingCompany = null;
        outpost.Relinquishing = false;

        SectorPoiPayload? payload = null;
        try
        {
            if (row.DataVersion == SectorPoiPayload.CurrentVersion)
                payload = JsonSerializer.Deserialize<SectorPoiPayload>(row.Payload, JsonOpts);
        }
        catch (Exception e)
        {
            Log.Error($"Sector POI payload parse failed for {row.PersistenceKey}: {e}");
        }

        if (payload != null)
        {

            if (TryComp(uid, out PersistentPoiComponent? poiComp) &&
                poiComp.PersistGrid &&
                !string.IsNullOrWhiteSpace(payload.GridYaml))
            {
                TryApplyGridYaml(uid, poiComp, payload.GridYaml!, payload.LayoutVersion);

                var key = poiComp.PersistenceKey;
                EntityUid? replacement = null;
                var q = EntityQueryEnumerator<PersistentPoiComponent>();
                while (q.MoveNext(out var other, out var otherPoi))
                {
                    if (otherPoi.PersistenceKey == key && Exists(other))
                    {
                        replacement = other;
                        break;
                    }
                }

                if (replacement != null && replacement != uid)
                    ApplyEconomyOnly(replacement.Value, outpost, payload);
                else
                    ApplyEconomyOnly(uid, outpost, payload);
            }
            else
            {
                ApplyEconomyOnly(uid, outpost, payload);
            }
        }

        Dirty(uid, outpost);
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
                    Durability = 1f,
                    RepairProgress = 1f,
                    PartsCostFull = h.PartsCostFull,
                    PartsSpent = 0f,
                    Expedite = false,
                    OwnerCkey = h.OwnerCkey,
                    Personal = h.Personal,
                    RoundsStored = h.RoundsStored + 1,
                    StoredFromPreviousRound = true,
                    AccruedUpkeepParts = h.AccruedUpkeepParts,
                    PartsBaseline = 0,
                });
            }

            Dirty(uid, drydock);
        }
    }

    private void OnRoundEnded(RoundEndedEvent args)
    {
        var serverId = ServerId;
        var query = EntityQueryEnumerator<PersistentPoiComponent>();
        while (query.MoveNext(out var uid, out var poi))
        {
            if (string.IsNullOrWhiteSpace(poi.PersistenceKey))
                continue;

            if (!TryComp(uid, out StrategicOutpostComponent? outpost))
                continue;

            var row = BuildRow(serverId, poi.PersistenceKey, uid, outpost);
            var key = poi.PersistenceKey;
            _ = SaveAsync(row, key);
        }
    }

    private async Task SaveAsync(SectorPersistentPoi row, string key)
    {
        try
        {
            await _db.UpsertSectorPersistentPoiAsync(row);
            Log.Info($"Saved persistent POI state for key '{key}'.");
        }
        catch (Exception e)
        {
            Log.Error($"Sector POI save failed for {key}: {e}");
        }
    }

    private SectorPersistentPoi BuildRow(
        string serverId,
        string key,
        EntityUid uid,
        StrategicOutpostComponent outpost)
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
        if (TryComp(uid, out PersistentPoiComponent? poi) && poi.PersistGrid)
        {
            payload.LayoutVersion = poi.LayoutVersion;
            payload.GridYaml = TrySerializeGrid(uid, poi);
        }

        return new SectorPersistentPoi
        {
            ServerId = serverId,
            PersistenceKey = key,
            OwnerCompany = outpost.Owner?.Id,
            Balance = outpost.Balance,
            BuyEnabled = outpost.BuyEnabled,
            SellEnabled = outpost.SellEnabled,
            Control = (int)outpost.Control,
            DataVersion = SectorPoiPayload.CurrentVersion,
            Payload = JsonSerializer.Serialize(payload, JsonOpts),
            UpdatedAt = DateTime.UtcNow,
        };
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

    private async Task RunOnMainThread(Action action)
    {
        await Task.Yield();
        action();
    }
}
