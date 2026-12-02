using System.Linq;
using Content.Server.Popups;
using Content.Server.Stack;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector;
using Content.Shared._Mono.Sector.Components;
using Content.Shared.Interaction;
using Content.Shared.Materials;
using Content.Shared.Stacks;
using Robust.Server.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sector;

public sealed partial class StrategicMaterialStorageSystem : EntitySystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _protos = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private StrategicDepotSystem _depot = default!;
    [Dependency] private StackSystem _stacks = default!;

    private TimeSpan _nextUiRefresh;

    public override void Initialize()
    {

        Subs.BuiEvents<StrategicMaterialStorageTerminalComponent>(StrategicMaterialStorageUiKey.Key,
            subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<StrategicMaterialWithdrawMessage>(OnWithdraw);
        });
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

    private void OnOpened(Entity<StrategicMaterialStorageTerminalComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateUi(ent.Owner, args.Actor);
    }

    [SubscribeLocalEvent]
    private void OnInteractUsing(Entity<StrategicMaterialStorageTerminalComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (!_depot.TryGetOutpostFromMachine(ent.Owner, out var grid, out _))
            return;

        if (!TryComp(grid, out StrategicMaterialStorageComponent? storage))
            return;

        if (!TryComp<PhysicalCompositionComponent>(args.Used, out var composition)
            || composition.MaterialComposition.Count == 0)
            return;

        var stackCount = 1;
        if (TryComp<StackComponent>(args.Used, out var stack))
            stackCount = stack.Count;

        var toAdd = new Dictionary<string, int>();
        var totalAdd = 0;
        foreach (var (mat, amountPer) in composition.MaterialComposition)
        {
            var id = mat.Id;
            if (storage.AllowedMaterials.Count > 0 && !storage.AllowedMaterials.Contains(id))
            {
                _popup.PopupEntity(Loc.GetString("strategic-mat-not-allowed", ("material", id)), ent.Owner, args.User);
                return;
            }

            var amount = amountPer * stackCount;
            toAdd[id] = toAdd.GetValueOrDefault(id) + amount;
            totalAdd += amount;
        }

        if (totalAdd <= 0)
            return;

        var used = storage.Materials.Values.Sum();
        if (used + totalAdd > storage.MaxUnits)
        {
            _popup.PopupEntity(Loc.GetString("strategic-mat-full"), ent.Owner, args.User);
            return;
        }

        args.Handled = true;
        foreach (var (id, amount) in toAdd)
        {
            storage.Materials[id] = storage.Materials.GetValueOrDefault(id) + amount;
        }

        QueueDel(args.Used);
        Dirty(grid, storage);
        _popup.PopupEntity(Loc.GetString("strategic-mat-deposited", ("amount", totalAdd)), ent.Owner, args.User);
        UpdateUi(ent.Owner, args.User);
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

        if (!_protos.TryIndex<MaterialPrototype>(args.MaterialId, out var matProto)
            || matProto.StackEntity is not { } stackProto)
        {
            _popup.PopupEntity(Loc.GetString("strategic-mat-no-stack"), ent.Owner, args.Actor);
            return;
        }

        storage.Materials[args.MaterialId] = have - amount;
        if (storage.Materials[args.MaterialId] <= 0)
            storage.Materials.Remove(args.MaterialId);

        Dirty(grid, storage);

        var spawned = SpawnAtPosition(stackProto, Transform(args.Actor).Coordinates);
        if (TryComp<StackComponent>(spawned, out var stackComp))
            _stacks.SetCount(spawned, amount, stackComp);

        _popup.PopupEntity(
            Loc.GetString("strategic-mat-withdrew", ("amount", amount), ("material", matProto.Name)),
            ent.Owner,
            args.Actor);
        UpdateUi(ent.Owner, args.Actor);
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
            if (_protos.TryIndex<MaterialPrototype>(id, out var mat))
                name = mat.Name;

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

        var cash = ComputeUpkeep(storage, storage.Materials.Values.Sum());
        if (cash <= 0)
            return;

        if (outpost.Balance < cash)
        {
            Dirty(grid, storage);
            return;
        }

        outpost.Balance -= cash;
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
