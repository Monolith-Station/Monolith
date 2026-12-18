using Content.Server._Mono.Maintenance;
using Content.Server._NF.Bank;
using Content.Server.Popups;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Audio;
using Content.Shared.Examine;
using Content.Shared.Hands.Components;
using Content.Shared.Stacks;
using Robust.Server.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicDepotSystem : EntitySystem
{
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _protos = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedStackSystem _stacks = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private BankSystem _bank = default!;
    [Dependency] private MachineMaintenanceSystem _maintenance = default!;
    [Dependency] private SharedAmbientSoundSystem _ambient = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;

    private Dictionary<string, Dictionary<StrategicResource, int>>? _byGood;
    private TimeSpan _nextUiRefresh;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<StrategicIoMachineComponent, ExaminedEvent>(OnExamined);
        Subs.BuiEvents<StrategicStockpileTerminalComponent>(StrategicStockpileUiKey.Key,
            subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnStockpileOpened);
            subs.Event<StrategicStockpileBuyMessage>(OnBuy);
            subs.Event<StrategicStockpileWithdrawMessage>(OnWithdraw);
        });

        _protos.PrototypesReloaded += _ => _byGood = null;
    }

    private void OnExamined(Entity<StrategicIoMachineComponent> ent, ref ExaminedEvent args)
    {
        var machine = ent.Comp;
        if (machine.Interval <= 0 || machine.Inputs.Count == 0 && machine.Outputs.Count == 0)
            return;

        args.PushMarkup(Loc.GetString("strategic-io-examine",
            ("seconds", machine.Interval),
            ("inputs", machine.Inputs.Count == 0 ? Loc.GetString("strategic-io-none") : FormatResources(machine.Inputs)),
            ("outputs", machine.Outputs.Count == 0 ? Loc.GetString("strategic-io-none") : FormatResources(machine.Outputs))));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<StrategicOutpostComponent>();
        while (query.MoveNext(out var grid, out var outpost))
        {
            TickClaim(grid, outpost);
            TickPassiveIncome(grid, outpost);
            TickIo(grid, outpost);
        }

        var materialQuery = EntityQueryEnumerator<StrategicMaterialStorageComponent, StrategicOutpostComponent>();
        while (materialQuery.MoveNext(out var grid, out var storage, out var outpost))
        {
            TickMaterialUpkeep(grid, storage, outpost);
        }

        if (_timing.CurTime < _nextUiRefresh)
            return;

        _nextUiRefresh = _timing.CurTime + TimeSpan.FromSeconds(0.5);
        UpdateMachineFeedback();
        RefreshOpenStockpileUis();
    }

    public bool TryGetOutpostFromMachine(EntityUid machine, out EntityUid grid, out StrategicOutpostComponent outpost)
    {
        grid = default!;
        outpost = null!;

        var xform = Transform(machine);
        if (xform.GridUid is not { } g)
            return false;

        if (!TryComp(g, out StrategicOutpostComponent? op))
            return false;

        grid = g;
        outpost = op;
        return true;
    }

    public void StartClaim(EntityUid grid, StrategicOutpostComponent outpost, ProtoId<CompanyPrototype> company)
    {
        outpost.Relinquishing = false;
        outpost.ClaimingCompany = company;
        outpost.ClaimStart = _timing.CurTime;
        outpost.ClaimProgress = 0f;
        if (outpost.Owner != company)
            outpost.Control = SectorControl.Contested;
        Dirty(grid, outpost);
    }

    public void StartRelinquish(EntityUid grid, StrategicOutpostComponent outpost)
    {
        outpost.Relinquishing = true;
        outpost.ClaimingCompany = null;
        outpost.ClaimStart = _timing.CurTime;
        outpost.ClaimProgress = 1f;
        Dirty(grid, outpost);
    }

    private bool TryGetActorCompany(EntityUid actor, out ProtoId<CompanyPrototype> company)
    {
        company = default;

        if (!TryComp(actor, out CompanyComponent? comp))
            return false;

        if (comp.CompanyName == "None" || string.IsNullOrWhiteSpace(comp.CompanyName.Id))
            return false;

        company = comp.CompanyName;
        return true;
    }

    private static bool SameCompany(ProtoId<CompanyPrototype>? a, ProtoId<CompanyPrototype>? b)
    {
        if (a == null || b == null)
            return false;

        return a.Value.Id == b.Value.Id;
    }

    private bool TryChargeActor(EntityUid actor, int cost)
    {
        if (cost <= 0)
            return true;

        if (TryComp<HandsComponent>(actor, out var hands))
        {
            foreach (var hand in hands.Hands.Values)
            {
                if (hand.HeldEntity is not { } held)
                    continue;

                if (!TryComp<StackComponent>(held, out var stack))
                    continue;

                var proto = MetaData(held).EntityPrototype?.ID;
                if (proto == null || (proto != "SpaceCash" && !proto.StartsWith("SpaceCash")))
                    continue;

                if (stack.Count < cost)
                    continue;

                _stacks.SetCount(held, stack.Count - cost, stack);
                if (stack.Count <= 0)
                    QueueDel(held);
                return true;
            }
        }

        return _bank.TryBankWithdraw(actor, cost);
    }

    private void OnWithdraw(Entity<StrategicStockpileTerminalComponent> ent, ref StrategicStockpileWithdrawMessage args)
    {
        if (!TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
            return;

        if (!TryGetActorCompany(args.Actor, out var company) || !SameCompany(outpost.Owner, company))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-not-owner"), ent.Owner, args.Actor);
            return;
        }

        var amount = Math.Clamp(args.Amount, 0, outpost.Balance);
        if (amount <= 0)
            return;

        outpost.Balance -= amount;
        Dirty(grid, outpost);

        var cash = SpawnAtPosition("SpaceCash", Transform(args.Actor).Coordinates);
        if (TryComp<StackComponent>(cash, out var stack))
            _stacks.SetCount(cash, amount, stack);

        _popup.PopupEntity(
            Loc.GetString("strategic-stockpile-cash-withdrawn", ("amount", amount), ("balance", outpost.Balance)),
            ent.Owner,
            args.Actor);
        UpdateStockpileUi(ent.Owner, args.Actor);
    }
}
