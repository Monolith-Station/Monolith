using System.Linq;
using Content.Server.Popups;
using Content.Server.Stack;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Interaction;
using Content.Shared.Materials;
using Content.Shared.Stacks;
using Robust.Server.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicMaterialStorageSystem : EntitySystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _protos = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private Depot.StrategicDepotSystem _depot = default!;
    [Dependency] private StackSystem _stacks = default!;

    private TimeSpan _nextUiRefresh;

    public override void Initialize()
    {
        Subs.BuiEvents<StrategicMaterialStorageTerminalComponent>(StrategicMaterialStorageUiKey.Key,
            subs =>
        {
            SubscribeLocalEvent<StrategicMaterialStorageTerminalComponent, InteractUsingEvent>(OnInteractUsing);

            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<StrategicMaterialWithdrawMessage>(OnWithdraw);
        });
    }

    private void OnInteractUsing(EntityUid uid, StrategicMaterialStorageTerminalComponent component, InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (!TryComp<StackComponent>(args.Used, out var stack))
            return;

        var protoId = MetaData(args.Used).EntityPrototype?.ID;
        if (string.IsNullOrWhiteSpace(protoId))
            return;

        if (!HasComp<MaterialComponent>(args.Used)
            && !(TryComp<PhysicalCompositionComponent>(args.Used, out var comp) && comp.MaterialComposition.Count > 0))
            return;

        var grid = Transform(uid).GridUid;
        if (grid == null)
        {
            _popup.PopupEntity(Loc.GetString("strategic-mat-no-grid"), uid, args.User);
            args.Handled = true;
            return;
        }

        if (!TryComp(grid.Value, out StrategicMaterialStorageComponent? storage))
        {
            _popup.PopupEntity(Loc.GetString("strategic-mat-no-storage"), uid, args.User);
            args.Handled = true;
            return;
        }

        if (storage.AllowedMaterials.Count > 0 && !storage.AllowedMaterials.Contains(protoId))
        {
            _popup.PopupEntity(Loc.GetString("strategic-mat-not-allowed", ("material", protoId)), uid, args.User);
            args.Handled = true;
            return;
        }

        var count = Math.Max(1, stack.Count);
        var used = storage.Materials.Values.Sum();
        if (used + count > storage.MaxUnits)
        {
            _popup.PopupEntity(Loc.GetString("strategic-mat-full"), uid, args.User);
            args.Handled = true;
            return;
        }

        args.Handled = true;
        storage.Materials[protoId] = storage.Materials.GetValueOrDefault(protoId) + count;
        Dirty(grid.Value, storage);
        QueueDel(args.Used);

        _popup.PopupEntity(Loc.GetString("strategic-mat-deposited", ("amount", count)), uid, args.User);
        UpdateUi(uid, args.User);
    }

    private void OnOpened(Entity<StrategicMaterialStorageTerminalComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateUi(ent.Owner, args.Actor);
    }

    private void OnWithdraw(Entity<StrategicMaterialStorageTerminalComponent> ent, ref StrategicMaterialWithdrawMessage args)
    {
        if (!_depot.TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
            return;

        if (!TryComp(grid, out StrategicMaterialStorageComponent? storage))
            return;

        if (!TryGetActorCompany(args.Actor, out var company)
            || outpost.Owner is not { } owner
            || owner.Id != company.Id)
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-not-owner"), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        if (string.IsNullOrWhiteSpace(args.MaterialId))
            return;

        var amount = Math.Max(1, args.Amount);
        var have = storage.Materials.GetValueOrDefault(args.MaterialId, 0);
        if (have < amount)
        {
            _popup.PopupEntity(Loc.GetString("strategic-mat-insufficient"), ent.Owner, args.Actor);
            return;
        }

        if (!_protos.TryIndex<EntityPrototype>(args.MaterialId, out var sheetProto))
        {
            _popup.PopupEntity(Loc.GetString("strategic-mat-no-stack"), ent.Owner, args.Actor);
            return;
        }

        storage.Materials[args.MaterialId] = have - amount;
        if (storage.Materials[args.MaterialId] <= 0)
            storage.Materials.Remove(args.MaterialId);

        Dirty(grid, storage);

        var spawned = _stacks.SpawnMultiple(args.MaterialId, amount, Transform(args.Actor).Coordinates);
        foreach (var entSpawned in spawned)
        {
            _stacks.TryMergeToContacts(entSpawned);
        }

        var name = sheetProto.Name;
        _popup.PopupEntity(
            Loc.GetString("strategic-mat-withdrew", ("amount", amount), ("material", name)),
            ent.Owner,
            args.Actor);
        UpdateUi(ent.Owner, args.Actor);
    }

    public override void Update(float frameTime)
    {
        var q = EntityQueryEnumerator<StrategicMaterialStorageComponent, StrategicOutpostComponent>();
        while (q.MoveNext(out var uid, out var storage, out var outpost))
        {
            TickUpkeep(uid, storage, outpost);
        }

        if (_timing.CurTime < _nextUiRefresh)
            return;

        _nextUiRefresh = _timing.CurTime + TimeSpan.FromSeconds(0.5);
        RefreshOpenUis();
    }

    private void UpdateUi(EntityUid terminal, EntityUid? actor = null)
    {
        if (!_depot.TryGetOutpostFromMachine(terminal, out var grid, out var outpost))
            return;

        if (!TryComp(grid, out StrategicMaterialStorageComponent? storage))
            return;

        var isOwner = actor != null
                      && TryGetActorCompany(actor.Value, out var company)
                      && outpost.Owner is { } owner
                      && owner.Id == company.Id;

        var used = storage.Materials.Values.Sum();
        var list = new List<StrategicMaterialEntryDto>();
        foreach (var (id, amount) in storage.Materials.OrderBy(kv => kv.Key))
        {
            var name = id;
            if (_protos.TryIndex<EntityPrototype>(id, out var entProto))
                name = entProto.Name;

            list.Add(new StrategicMaterialEntryDto
            {
                MaterialId = id,
                Name = name,
                Amount = amount,
            });
        }

        _ui.SetUiState(terminal,
            StrategicMaterialStorageUiKey.Key,
            new StrategicMaterialStorageBoundUserInterfaceState
        {
            OutpostName = MetaData(grid).EntityName,
            Used = used,
            MaxUnits = storage.MaxUnits,
            NextUpkeepCash = ComputeUpkeep(storage, used),
            Balance = outpost.Balance,
            IsOwner = isOwner,
            Materials = list,
        });
    }

    private void RefreshOpenUis()
    {
        var query = EntityQueryEnumerator<StrategicMaterialStorageTerminalComponent, UserInterfaceComponent>();
        while (query.MoveNext(out var uid, out _, out var ui))
        {
            if (!_ui.IsUiOpen((uid, ui), StrategicMaterialStorageUiKey.Key))
                continue;

            foreach (var actor in _ui.GetActors((uid, ui), StrategicMaterialStorageUiKey.Key))
            {
                UpdateUi(uid, actor);
            }
        }
    }

    private static int ComputeUpkeep(StrategicMaterialStorageComponent storage, int n)
    {
        if (n <= 0)
            return 0;

        var cost = storage.UpkeepBaseCash
                   + storage.UpkeepLinearPerUnit * n
                   + storage.UpkeepQuadraticPerUnit * n * n;
        return Math.Clamp((int)Math.Ceiling(cost), 0, storage.UpkeepCashCap);
    }

    private void TickUpkeep(EntityUid grid, StrategicMaterialStorageComponent storage, StrategicOutpostComponent outpost)
    {
        if (storage.UpkeepIntervalSeconds <= 0f)
            return;

        if (storage.NextUpkeep <= TimeSpan.Zero)
        {
            storage.NextUpkeep = _timing.CurTime + TimeSpan.FromSeconds(storage.UpkeepIntervalSeconds);
            Dirty(grid, storage);
            return;
        }

        if (_timing.CurTime < storage.NextUpkeep)
            return;

        storage.NextUpkeep = _timing.CurTime + TimeSpan.FromSeconds(storage.UpkeepIntervalSeconds);

        var used = storage.Materials.Values.Sum();
        var cash = ComputeUpkeep(storage, used);
        if (cash <= 0)
        {
            Dirty(grid, storage);
            return;
        }

        if (outpost.Balance >= cash)
        {
            outpost.Balance -= cash;
            Dirty(grid, outpost);
            Dirty(grid, storage);
            return;
        }

        var seizeFraction = storage.UnpaidSeizeFraction;
        var keys = storage.Materials.Keys.ToList();
        foreach (var key in keys)
        {
            var have = storage.Materials[key];
            var lose = Math.Max(1, (int)Math.Ceiling(have * seizeFraction));
            lose = Math.Min(lose, have);
            var left = have - lose;
            if (left <= 0)
                storage.Materials.Remove(key);
            else
                storage.Materials[key] = left;
        }

        if (outpost.Balance > 0)
            outpost.Balance = 0;

        Dirty(grid, outpost);
        Dirty(grid, storage);
    }

    private bool TryGetActorCompany(EntityUid actor, out ProtoId<CompanyPrototype> company)
    {
        company = default;
        if (!TryComp(actor, out CompanyComponent? comp))
            return false;

        if (comp.CompanyName.Id is "None" or null or "")
            return false;

        company = comp.CompanyName;
        return true;
    }
}
