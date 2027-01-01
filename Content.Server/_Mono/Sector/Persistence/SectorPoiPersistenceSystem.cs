using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Content.Server._Mono.Construction;
using Content.Server._Mono.Sector.Control;
using Content.Server._Mono.Sector.Depot;
using Content.Server._NF.PublicTransit;
using Content.Server._Mono.SlotMachine;
using Content.Server.Administration.Logs;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.Station.Events;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.CCVar;
using Content.Shared.Database;
using Content.Shared.Stacks;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.Map.Events;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorPoiPersistenceSystem : EntitySystem
{
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private SlotMachineSystem _slots = default!;
    [Dependency] private StrategicDepotSystem _depot = default!;
    [Dependency] private PublicTransitSystem _transit = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private ITaskManager _tasks = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    [Dependency] private IAdminLogManager _audit = default!;

    private Task _saves = Task.CompletedTask;
    private bool _wipedAll;
    private Task<Dictionary<string, SectorPersistentPoi>?>? _loading;
    private Dictionary<string, EntityUid> _restoredGrids = new();
    private Dictionary<string, bool> _gridFallbacks = new();
    private Dictionary<string, SectorPoiPayload> _payloads = new();
    private HashSet<string> _skipSave = new();
    private BeforeEntityReadEvent? _migrations;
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
        SubscribeLocalEvent<PoiPipeGasComponent, NodeGroupsRebuilt>(RestorePipeGas);
        SubscribeLocalEvent<ConstructionPartsLoadedComponent, MapInitEvent>((uid, comp, _) => RemCompDeferred(uid, comp));
        SubscribeLocalEvent<StationPostInitEvent>(OnStationPostInit);
        SubscribeLocalEvent<LoadingMapsEvent>(_ =>
        {
            _spawnedKeys.Clear();
            _skipSave.Clear();
            _wipedAll = false;
            _payloads.Clear();
            _migrations = null;
            _restoredGrids.Clear();
            _gridFallbacks.Clear();
            _loading = LoadAsync(ServerId);
        });
        SubscribeLocalEvent<GameRunLevelChangedEvent>(OnRunLevelChanged);
    }

    internal string ServerId => _cfg.GetCVar(CCVars.ServerId);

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
        if (_wipedAll || string.IsNullOrWhiteSpace(key) || _loading == null || _skipSave.Contains(key))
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
            if (payload.Hulls.Any(hull => hull == null || string.IsNullOrWhiteSpace(hull.Vessel) ||
                    hull.RepairProgress is < 0 or > 1 || !Enum.IsDefined(hull.Security)))
                throw new JsonException("Missing or invalid stored hull data.");

            ValidateLoading(key, payload);
            SlotMachineSystem.ValidateCasino(payload.CasinoV1);
            if (payload.CasinoV1 is { } casino && (row.Balance < 0 || casino.Owner != row.OwnerCompany))
                throw new JsonException("Invalid POI casino treasury or owner.");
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

    private void OnStationPostInit(ref StationPostInitEvent args)
    {
        foreach (var grid in args.Station.Comp.Grids)
        {
            if (TryComp<PersistentPoiComponent>(grid, out var poi) && LifeStage(grid) == EntityLifeStage.MapInitialized)
                ApplyState((grid, poi));
        }
    }

    private void OnMapInit(Entity<PersistentPoiComponent> ent, ref MapInitEvent args) => ApplyState(ent);

    private void ApplyState(Entity<PersistentPoiComponent> ent)
    {
        var key = ent.Comp.PersistenceKey;
        if (_wipedAll || _loading == null || ent.Comp.ReadyToSave || string.IsNullOrWhiteSpace(key) || _skipSave.Contains(key) ||
            !TryComp(ent, out StrategicOutpostComponent? outpost))
            return;

        var gridFallback = _gridFallbacks.TryGetValue(key, out var fallbackApplied);
        if (fallbackApplied)
            return;

        if (HasComp<CasinoHouseComponent>(ent))
        {
            _skipSave.Add(key);
            Log.Error($"Unexpected casino balance before POI restore for '{key}'. Preserving previous save.");
            return;
        }

        if (GetState(key) is not { } state)
        {
            ent.Comp.ReadyToSave = !_skipSave.Contains(key);
            return;
        }

        var (row, payload) = state;
        var expectsGrid = ent.Comp.PersistGrid && !string.IsNullOrWhiteSpace(payload.GridYaml) &&
            (string.IsNullOrWhiteSpace(payload.LayoutVersion) || payload.LayoutVersion == ent.Comp.LayoutVersion);
        if (!gridFallback && ((expectsGrid && _restoredGrids.GetValueOrDefault(key) != ent.Owner) || !HasRequiredStorage(ent, payload)))
        {
            Log.Error($"Missing POI grid or storage for '{key}'. Preserving previous save.");
            return;
        }

        outpost.BuyEnabled = row.BuyEnabled;
        outpost.SellEnabled = row.SellEnabled;
        var owner = ParseCompany(row.OwnerCompany);
        if (owner == null && !string.IsNullOrWhiteSpace(row.OwnerCompany) && row.OwnerCompany != "None")
            Log.Warning($"POI '{row.PersistenceKey}': missing company '{row.OwnerCompany}', reverting to unclaimed.");

        _depot.ResetClaim(outpost, owner);
        _transit.SetBusStopOverride(ent, payload.BusStopOverride);
        if (gridFallback)
        {
            _gridFallbacks[key] = true;
            Dirty(ent, outpost);
            Log.Info($"Loaded ownership and settings for POI '{key}' on the base layout. Saved assets remain in its snapshot.");
            return;
        }

        outpost.Balance = row.Balance;
        outpost.ControlSeconds.Clear();
        if (payload.ControlSeconds != null)
        {
            foreach (var (id, seconds) in payload.ControlSeconds)
            {
                if (seconds > 0 && double.IsFinite(seconds) && ParseCompany(id) != null)
                    outpost.ControlSeconds[id] = seconds;
            }
        }
        if (payload.StationUpgrades != null)
            EntityManager.System<StrategicControlSystem>().RestoreUpgrades(ent, outpost, payload.StationUpgrades);
        outpost.Defenses.Clear();
        if (owner != null && payload.Defenses is { Count: > 0 })
        {
            var security = _prototypes.Index<StrategicSecurityPrototype>(StrategicSecurityPrototype.Outpost);
            foreach (var name in payload.Defenses)
            {
                if (Enum.TryParse<StrategicInterlock>(name, out var kind) && security.CanInstall(outpost.Defenses, kind))
                    outpost.Defenses.Add(kind);
            }
        }
        ApplyEconomyOnly(ent, outpost, payload);
        _slots.RestoreCasino(ent, payload.CasinoV1);
        ent.Comp.ReadyToSave = true;
        Dirty(ent, outpost);
        Log.Info($"Loaded persistent POI state for key '{row.PersistenceKey}'.");
    }

    private bool HasRequiredStorage(EntityUid uid, SectorPoiPayload payload)
    {
        if (payload.Materials.Count != 0 && !HasComp<StrategicMaterialStorageComponent>(uid))
            return false;

        return HasComp<DrydockComponent>(uid) || (payload.Hulls.Count == 0 && payload.CompanyGuns.Count == 0 &&
            payload.PersonalGuns.Count == 0 && payload.DrydockAuthorizedCompanies.Count == 0 && payload.LoadingStockV1 == null);
    }

    private void ApplyEconomyOnly(EntityUid uid, StrategicOutpostComponent outpost, SectorPoiPayload payload)
    {
        outpost.Pools = ParseResourceDict(payload.Pools);
        outpost.ResourcePrices = ParseResourceDict(payload.ResourcePrices);
        outpost.DisabledShopOffers = new();
        foreach (var id in payload.DisabledShopOffers)
        {
            if (!string.IsNullOrWhiteSpace(id) && _prototypes.HasIndex<StrategicShopOfferPrototype>(id))
                outpost.DisabledShopOffers.Add(id);
        }

        outpost.ShopPrices.Clear();
        if (payload.ShopPrices is { } prices)
        {
            foreach (var id in outpost.ShopOffers)
            {
                if (prices.TryGetValue(id.Id, out var price) && price is > 0 and <= StrategicShopOfferPrototype.MaxOwnerPrice &&
                    _prototypes.TryIndex(id, out var offer) && offer.CanSetOwnerPrice)
                    outpost.ShopPrices[id] = price;
            }
        }

        outpost.DrydockExtraCompanies = ParseCompanies(payload.DrydockExtraCompanies);
        if (TryComp(uid, out StrategicMaterialStorageComponent? mats))
        {
            mats.Materials = new();
            foreach (var (id, count) in payload.Materials)
            {
                if (count <= 0 || ResolveSavedEntity(id) is not { } proto || !proto.HasComp<StackComponent>(Factory))
                    continue;

                mats.Materials[proto.ID] = mats.Materials.GetValueOrDefault(proto.ID) + count;
            }

            Dirty(uid, mats);
        }

        if (TryComp(uid, out DrydockComponent? drydock))
        {
            drydock.AuthorizedCompanies = ParseCompanies(payload.DrydockAuthorizedCompanies);
            drydock.CompanyGuns = RestoreGuns(payload.CompanyGuns);
            drydock.PersonalGuns.Clear();
            foreach (var (owner, guns) in payload.PersonalGuns)
            {
                if (!string.IsNullOrWhiteSpace(owner) && guns != null)
                    drydock.PersonalGuns[owner] = RestoreGuns(guns);
            }
            RestoreLoadingStock(drydock, payload.LoadingStockV1);
            drydock.StoredHulls.Clear();

            foreach (var h in payload.Hulls)
            {
                if (string.IsNullOrWhiteSpace(h.Vessel) || !_prototypes.TryIndex<VesselPrototype>(h.Vessel, out var vessel))
                {
                    Log.Warning($"Skipping stored hull '{h.Id}' at {ToPrettyString(uid)}: missing vessel '{h.Vessel}'.");
                    continue;
                }

                var locked = !h.Personal && h.Security == DrydockSecurity.Company;
                var depositor = h.Personal ? null : ParseCompany(h.DepositorCompany);
                if (locked && depositor == null && !string.IsNullOrWhiteSpace(h.DepositorCompany))
                    depositor = new ProtoId<CompanyPrototype>(h.DepositorCompany);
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
                    DepositorCompany = locked || h.Personal ? depositor : depositor ?? outpost.Owner,
                    Security = locked || depositor != null ? h.Security : DrydockSecurity.None,
                    RoundsStored = h.RoundsStored + 1,
                    StoredFromPreviousRound = true,
                    Hardpoints = h.Hardpoints == null ? LegacyHardpoints(vessel) : RestoreHardpoints(h.Hardpoints),
                    AccruedUpkeepParts = h.AccruedUpkeepParts,
                    PartsBaseline = Math.Clamp(h.PartsBaseline, 0, Math.Max(0, h.PartsCostFull)),
                });
                if (h.LoadingV1 != null)
                    _loadingDock.SetLoading(drydock.StoredHulls[^1], h.LoadingV1);
            }
        }
    }

    private string? ResolveGun(string? id)
    {
        return !string.IsNullOrWhiteSpace(id) && ResolveSavedEntity(id) is { } proto && StoredHardpoint.CanStore(proto, Factory)
            ? proto.ID
            : null;
    }

    private Dictionary<string, int> RestoreGuns(Dictionary<string, int> guns)
    {
        var stock = new Dictionary<string, int>();
        foreach (var (id, count) in guns)
        {
            if (count > 0 && ResolveGun(id) is { } gun)
                stock[gun] = stock.GetValueOrDefault(gun) + count;
        }
        return stock;
    }

    private List<StoredHardpoint> RestoreHardpoints(List<StoredHardpoint> saved)
    {
        var slots = new List<StoredHardpoint>(saved.Count);
        var seen = new HashSet<Vector2i>();
        foreach (var slot in saved)
        {
            if (string.IsNullOrWhiteSpace(slot.Mount) || !seen.Add(new Vector2i(slot.X, slot.Y)))
                continue;

            var mount = ResolveSavedEntity(slot.Mount);
            slots.Add(slot with
            {
                Mount = mount != null && mount.HasComp<HardpointComponent>(Factory) ? mount.ID : slot.Mount,
                Gun = ResolveGun(slot.Gun),
            });
        }
        return slots;
    }

    private void OnRunLevelChanged(GameRunLevelChangedEvent args)
    {
        if (args.Old == GameRunLevel.InRound)
            SaveAll();

        _inRound = args.New == GameRunLevel.InRound;
        if (_inRound)
        {
            _loading = null;
            _restoredGrids.Clear();
            _legacyHardpoints.Clear();
            _payloads.Clear();
            _migrations = null;
        }
    }

    internal void Wipe(IConsoleShell shell, string? key)
    {
        var server = ServerId;
        var actor = shell.Player?.UserId.ToString() ?? "server console";
        var scope = key == null ? $"all POIs on '{server}'" : $"POI '{key.ReplaceLineEndings(" ")}' on '{server}'";
        _audit.Add(LogType.AdminCommands, LogImpact.High, $"{actor} requested a wipe of {scope}.");
        if (key == null)
        {
            _wipedAll = true;
            _payloads.Clear();
            _restoredGrids.Clear();
        }
        else
        {
            _skipSave.Add(key);
            _payloads.Remove(key);
            _restoredGrids.Remove(key);
        }

        _saves = WipeAsync(_saves);

        async Task WipeAsync(Task previous)
        {
            (int Pois, int Characters) result;
            try
            {
                await previous;
                result = await _db.WipeSectorPersistentPoiAsync(server, key);
                EntityManager.System<SectorCharacterCustodySystem>().Invalidate(server, key);
            }
            catch (Exception e)
            {
                _audit.Add(LogType.AdminCommands, LogImpact.High, $"{actor} failed to wipe {scope}: {e.GetType().Name}.");
                Log.Error($"Failed to wipe {scope}: {e.GetType().Name}");
                shell.WriteError(Loc.GetString("strategic-wipe-failed"));
                return;
            }

            _audit.Add(LogType.AdminCommands, LogImpact.High,
                $"{actor} wiped {scope}: {result.Pois} POIs, {result.Characters} stored characters.");
            shell.WriteLine(Loc.GetString("strategic-wipe-result", ("pois", result.Pois), ("characters", result.Characters)));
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
        if (_wipedAll || _ticker.CurrentPreset?.DisablePoiSaving == true)
            return;

        var serverId = ServerId;
        var unique = new Dictionary<string, Entity<PersistentPoiComponent, StrategicOutpostComponent>>();
        var query = AllEntityQuery<PersistentPoiComponent, StrategicOutpostComponent>();
        while (query.MoveNext(out var uid, out var poi, out var outpost))
        {
            var key = poi.PersistenceKey;
            if (string.IsNullOrWhiteSpace(key) || _skipSave.Contains(key) || _gridFallbacks.ContainsKey(key) || TerminatingOrDeleted(uid) ||
                EntityManager.IsQueuedForDeletion(uid))
                continue;

            if (!unique.TryAdd(key, (uid, poi, outpost)))
            {
                unique.Remove(key);
                _skipSave.Add(key);
                Log.Error($"Duplicate POI key '{key}' on {ToPrettyString(uid)}. Preserving previous save.");
            }
        }

        var saves = new List<Task> { _saves };
        foreach (var site in unique.Values)
        {
            if (site.Comp1.ReadyToSave)
                saves.Add(SaveAsync(serverId, site, _saves));
        }
        _saves = Task.WhenAll(saves);
    }

    private async Task<bool?> SaveAsync(string serverId, Entity<PersistentPoiComponent, StrategicOutpostComponent> site,
        Task previous, PendingStorage? storage = null)
    {
        var (uid, poi, outpost) = site;
        var key = poi.PersistenceKey;
        var committing = false;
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
            var payload = BuildPayload(key, uid, outpost);
            var snapshot = poi.PersistGrid ? CaptureGrid(key, uid, payload) : null;
            payload.LayoutVersion = poi.PersistGrid ? poi.LayoutVersion : null;
            row.Payload = await Task.Run(() =>
            {
                if (snapshot != null)
                {
                    payload.GridYaml = WriteGrid(snapshot, storage?.Body.BerthKey);
                    if (string.IsNullOrWhiteSpace(payload.GridYaml))
                        throw new InvalidOperationException("Empty POI grid snapshot.");
                }

                return JsonSerializer.Serialize(payload, JsonOpts);
            });

            await previous;
            if (storage != null)
            {
                if (!CanCommitStorage(storage, uid))
                    return false;

                committing = true;
                return await _db.StoreCharacterAsync(storage.Account, storage.ProfileCompany, row, storage.Body);
            }

            await _db.UpsertSectorPersistentPoiAsync(row);
            Log.Info($"Saved persistent POI state for key '{key}'.");
            return true;
        }
        catch (Exception e)
        {
            if (storage != null)
            {
                Log.Error($"Failed to store an occupant at '{key}': {e.GetType().Name}.");
                return committing ? null : false;
            }

            Log.Error($"Sector POI save failed for '{key}'. Preserving previous save: {e}");
            return false;
        }
    }

    private SectorPoiPayload BuildPayload(string key, EntityUid uid, StrategicOutpostComponent outpost)
    {
        _depot.AccrueControl(outpost);
        var payload = new SectorPoiPayload
        {
            ControlSeconds = outpost.ControlSeconds.Count == 0 ? null : new(outpost.ControlSeconds),
            StationUpgrades = outpost.StationUpgrades.Count == 0 ? null : new(outpost.StationUpgrades),
            BusStopOverride = _transit.GetBusStopOverride(uid),
            CasinoV1 = _slots.CaptureCasino(uid),
            Pools = ResourceDictToString(outpost.Pools),
            Defenses = outpost.Defenses.Select(kind => kind.ToString()).ToList(),
            ResourcePrices = ResourceDictToString(outpost.ResourcePrices),
            DisabledShopOffers = outpost.DisabledShopOffers.Select(p => p.Id).ToList(),
            ShopPrices = outpost.ShopPrices.Count == 0 ? null : outpost.ShopPrices.ToDictionary(p => p.Key.Id, p => p.Value),
            DrydockExtraCompanies = outpost.DrydockExtraCompanies.Select(p => p.Id).ToList(),
        };

        if (TryComp(uid, out StrategicMaterialStorageComponent? mats))
            payload.Materials = new Dictionary<string, int>(mats.Materials);

        if (TryComp(uid, out DrydockComponent? drydock))
        {
            payload.DrydockAuthorizedCompanies = drydock.AuthorizedCompanies.Select(p => p.Id).ToList();
            payload.CompanyGuns = new(drydock.CompanyGuns);
            payload.LoadingStockV1 = CaptureLoadingStock(drydock);
            foreach (var (owner, guns) in drydock.PersonalGuns)
            {
                if (guns.Count > 0)
                    payload.PersonalGuns[owner] = new(guns);
            }
            foreach (var h in drydock.StoredHulls)
            {
                var completeOvernight = !h.StoredFromPreviousRound;
                payload.Hulls.Add(new SectorPoiHullPayload
                {
                    Id = h.Id,
                    Vessel = h.Vessel.Id,
                    CustomName = h.CustomName,
                    Durability = completeOvernight ? 1f : h.Durability,
                    RepairProgress = completeOvernight ? 1f : h.RepairProgress,
                    PartsCostFull = h.PartsCostFull,
                    PartsSpent = completeOvernight ? h.PartsCostFull : Drydock.DrydockSystem.NormalPartsCredit(drydock, h),
                    OwnerCkey = h.OwnerCkey,
                    Personal = h.Personal,
                    DepositorCompany = h.DepositorCompany?.Id,
                    Security = h.Security,
                    RoundsStored = h.RoundsStored,
                    Hardpoints = new(h.Hardpoints),
                    LoadingV1 = _loadingDock.GetLoading(h),
                    AccruedUpkeepParts = h.AccruedUpkeepParts,
                    PartsBaseline = h.PartsBaseline,
                });
            }
        }

        ValidateLoading(key, payload);
        return payload;
    }

    private static Dictionary<StrategicResource, int> ParseResourceDict(Dictionary<string, int> src)
    {
        var dst = new Dictionary<StrategicResource, int>();
        foreach (var (k, v) in src)
        {
            if (Enum.TryParse<StrategicResource>(k, true, out var res) && Enum.IsDefined(res))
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

    private ProtoId<CompanyPrototype>? ParseCompany(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id == "None" || !_prototypes.HasIndex<CompanyPrototype>(id))
            return null;

        return new ProtoId<CompanyPrototype>(id);
    }

    private List<ProtoId<CompanyPrototype>> ParseCompanies(List<string> ids)
    {
        var companies = new List<ProtoId<CompanyPrototype>>();
        foreach (var id in ids)
        {
            if (ParseCompany(id) is { } company && !companies.Contains(company))
                companies.Add(company);
        }

        return companies;
    }

    private EntityPrototype? ResolveSavedEntity(string id)
    {
        if (_prototypes.TryIndex<EntityPrototype>(id, out var proto))
            return proto;

        if (_migrations == null)
        {
            _migrations = new BeforeEntityReadEvent();
            RaiseLocalEvent(_migrations);
        }

        return _migrations.RenamedPrototypes.TryGetValue(id, out var replacement) &&
               !_migrations.DeletedPrototypes.Contains(replacement) &&
               _prototypes.TryIndex<EntityPrototype>(replacement, out proto) ? proto : null;
    }
}
