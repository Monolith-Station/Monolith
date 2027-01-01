using Content.Server._Mono.Maintenance;
using Content.Server._Mono.Sector.Persistence;
using Content.Server._NF.Bank;
using Content.Server.Popups;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Audio;
using Content.Shared.Examine;
using Content.Shared.GameTicking;
using Content.Shared.Hands.Components;
using Content.Shared.Interaction;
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
    [Dependency] private StrategicReplacementSystem _replacements = default!;
    [Dependency] private SharedAmbientSoundSystem _ambient = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;

    private Dictionary<string, Dictionary<StrategicResource, int>>? _byGood;
    private TimeSpan _nextUiRefresh;

    public override void Initialize()
    {
        base.Initialize();
        InitializeMoving();
        SubscribeLocalEvent<StrategicOutpostComponent, MapInitEvent>((_, site, _) => site.ControlSince = _timing.CurTime);
        SubscribeLocalEvent<RoundStartedEvent>(args =>
        {
            var sites = AllEntityQuery<StrategicOutpostComponent>();
            while (sites.MoveNext(out _, out var site))
                site.ControlSince = _timing.CurTime;
        });

        SubscribeLocalEvent<StrategicIoMachineComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<StrategicStockpileTerminalComponent, InteractUsingEvent>(OnStockpileInteractUsing);
        SubscribeLocalEvent<StrategicControlTerminalComponent, InteractUsingEvent>(OnControlInteractUsing);
        Subs.BuiEvents<StrategicStockpileTerminalComponent>(StrategicStockpileUiKey.Key,
            subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnStockpileOpened);
            subs.Event<StrategicStockpileBuyMessage>(OnBuy);
            subs.Event<StrategicStockpileWithdrawMessage>(OnWithdraw);
        });

        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        _byGood = null;
        if (args.Removed == null || !args.Removed.TryGetValue(typeof(CompanyPrototype), out var removed))
            return;

        var query = AllEntityQuery<StrategicOutpostComponent>();
        while (query.MoveNext(out var uid, out var outpost))
        {
            var dirty = outpost.DrydockExtraCompanies.RemoveAll(company => removed.Contains(company.Id)) > 0;
            if (TryComp(uid, out DrydockComponent? drydock))
            {
                drydock.AuthorizedCompanies.RemoveAll(company => removed.Contains(company.Id));
                foreach (var hull in drydock.StoredHulls)
                {
                    if (hull.Security == DrydockSecurity.Company ||
                        hull.DepositorCompany is not { } depositor || !removed.Contains(depositor.Id))
                        continue;

                    hull.DepositorCompany = null;
                    hull.Security = DrydockSecurity.None;
                }
            }

            if (outpost.Owner is { } owner && removed.Contains(owner.Id))
            {
                ResetClaim(outpost, null);
                dirty = true;
            }

            if (outpost.ClaimingCompany is { } claimant && removed.Contains(claimant.Id))
            {
                ResetClaim(outpost, outpost.Owner);
                dirty = true;
            }

            if (dirty)
                Dirty(uid, outpost);
        }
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
        args.PushMarkup(Loc.GetString(IsMachineRunning(ent, machine) ? "strategic-io-running" : "strategic-io-stopped"));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<StrategicOutpostComponent>();
        while (query.MoveNext(out var grid, out var outpost))
        {
            if (outpost.ClaimStart != null && _timing.CurTime >= _nextUiRefresh)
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
        if (xform.GridUid is not { } g || !EquipmentInService(machine, xform) || !_replacements.MatchesSite(machine, g))
            return false;

        if (!TryComp(g, out StrategicOutpostComponent? op))
            return false;

        grid = g;
        outpost = op;
        return true;
    }

    internal int ControlSeconds(StrategicOutpostComponent site)
    {
        if (site.Owner is not { } owner)
            return 0;
        var seconds = site.ControlSeconds.GetValueOrDefault(owner.Id);
        if (site.Control == SectorControl.Controlled && site.ClaimStart == null)
            seconds += Math.Max(0, (_timing.CurTime - site.ControlSince).TotalSeconds);
        return (int) Math.Min(seconds, int.MaxValue);
    }

    internal void AccrueControl(StrategicOutpostComponent site)
    {
        if (site.Control == SectorControl.Controlled && site.ClaimStart == null && site.Owner is { } owner)
        {
            var elapsed = Math.Max(0, (_timing.CurTime - site.ControlSince).TotalSeconds);
            site.ControlSeconds[owner.Id] = site.ControlSeconds.GetValueOrDefault(owner.Id) + elapsed;
        }
        site.ControlSince = _timing.CurTime;
    }

    internal void SetOutpostControl(StrategicOutpostComponent outpost, SectorControl control, ProtoId<CompanyPrototype>? owner)
    {
        AccrueControl(outpost);
        outpost.StockAccessRevision++;
        outpost.ControlRevision++;
        if (outpost.Owner != owner)
            outpost.OwnershipRevision++;
        outpost.Owner = owner;
        outpost.Control = control;
    }

    public void ResetClaim(StrategicOutpostComponent outpost, ProtoId<CompanyPrototype>? owner)
    {
        if (owner == null)
            outpost.Defenses.Clear();
        SetOutpostControl(outpost, owner == null ? SectorControl.Unclaimed : SectorControl.Controlled, owner);
        outpost.ClaimStart = null;
        outpost.Capture = null;
        outpost.ClaimProgress = owner == null ? 0f : 1f;
        outpost.ClaimingCompany = null;
        outpost.Relinquishing = false;
    }

    public bool TryGetActorCompany(EntityUid actor, out ProtoId<CompanyPrototype> company)
    {
        company = default;
        if (!TryComp(actor, out CompanyComponent? comp) || comp.CompanyName.Id is null or "None" ||
            !_protos.HasIndex(comp.CompanyName))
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

                if (!TryComp<StackComponent>(held, out var stack) || !IsSpendableCash(held, stack) || stack.Count < cost)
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
