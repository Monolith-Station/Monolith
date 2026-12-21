using System.Numerics;
using System.Text;
using Content.Server.GameTicking;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Ships.Components;
using Content.Shared.GameTicking;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server._Mono.Sector;

public sealed partial class SectorSystem : EntitySystem
{
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private const int MaxControlChanges = 8;
    private Queue<(EntityUid Grid, string? Previous, string? Current, bool Transfer)> _controlChanges = new();
    private List<SectorMapOutpostDto> _sites = new();
    private SectorTerritories _territories = new();

    public bool TryGetOutpostOnGrid(EntityUid grid, out Entity<StrategicOutpostComponent> outpost)
    {
        if (TryComp<StrategicOutpostComponent>(grid, out var comp))
        {
            outpost = (grid, comp);
            return true;
        }

        outpost = default;
        return false;
    }

    public bool TryGetOutpostFromDepot(EntityUid depot, out Entity<StrategicOutpostComponent> outpost)
    {
        var grid = _xform.GetGrid(depot);
        if (grid == null)
        {
            outpost = default;
            return false;
        }

        return TryGetOutpostOnGrid(grid.Value, out outpost);
    }

    public void AddResource(Entity<StrategicOutpostComponent> outpost, StrategicResource resource, int amount)
    {
        outpost.Comp.Pools.TryGetValue(resource, out var cur);
        outpost.Comp.Pools[resource] = Math.Max(0, cur + amount);
        Dirty(outpost);
    }

    public void SetControl(Entity<StrategicOutpostComponent> outpost, SectorControl control, ProtoId<CompanyPrototype>? owner)
    {
        Depot.StrategicDepotSystem.SetOutpostControl(outpost.Comp, control, owner);
        Dirty(outpost);
    }

    public (SectorControl Control, ProtoId<CompanyPrototype>? Owner) GetSectorControl(Vector2 world)
    {
        _sites.Clear();
        CollectSites(_sites);
        _territories.Update(_sites);
        if (_territories.TerritoryAt(world) is not { } index)
            return (SectorControl.Unclaimed, null);

        var site = _sites[index];
        return (site.Control, site.Control == SectorControl.Controlled ? site.Owner : null);
    }

    public SectorMapStateMessage BuildMapState()
    {
        var msg = new SectorMapStateMessage();
        CollectSites(msg.Outposts);
        return msg;
    }

    private bool IsPublicSite(EntityUid uid, IFFComponent iff, TransformComponent xform)
    {
        const IFFFlags excluded = IFFFlags.Hide | IFFFlags.HideLabel | IFFFlags.HideLabelAlways | IFFFlags.IsPlayerShuttle;
        return xform.MapID == _ticker.DefaultMap && (iff.Flags & excluded) == 0 && !HasComp<VesselComponent>(uid) &&
               !EntityManager.IsQueuedForDeletion(uid);
    }

    private void CollectSites(List<SectorMapOutpostDto> sites)
    {
        var query = EntityQueryEnumerator<StationMemberComponent, MapGridComponent, IFFComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out _, out var iff, out var xform))
        {
            if (!IsPublicSite(uid, iff, xform))
                continue;

            var site = new SectorMapOutpostDto();
            if (TryComp(uid, out StrategicOutpostComponent? outpost))
            {
                site.Capturable = true;
                site.SectorRadius = outpost.SectorRadius;
                site.Control = outpost.Control;
                site.Owner = outpost.Owner;
                site.Fuel = outpost.Pools.GetValueOrDefault(StrategicResource.Fuel);
                site.Munitions = outpost.Pools.GetValueOrDefault(StrategicResource.Munitions);
                site.Parts = outpost.Pools.GetValueOrDefault(StrategicResource.Parts);
            }
            else if (TryComp(uid, out CompanyComponent? company) && company.CompanyName != "None" &&
                     _prototypes.HasIndex(company.CompanyName) && !company.SectorHidden)
            {
                site.SectorRadius = company.SectorRadius;
                site.Control = SectorControl.Controlled;
                site.Owner = company.CompanyName;
            }
            else
                continue;

            site.Grid = GetNetEntity(uid);
            site.Name = Name(uid);
            site.WorldPos = _xform.GetWorldPosition(xform);
            sites.Add(site);
        }
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<RequestSectorMapMessage>(OnRequestMap);
        SubscribeLocalEvent<RoundEndTextAppendEvent>(AppendControlChanges);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _controlChanges.Clear());
    }

    private bool IsPublicOutpost(EntityUid grid)
    {
        return !TerminatingOrDeleted(grid) && !IsPaused(grid) && HasComp<StrategicOutpostComponent>(grid) &&
               HasComp<StationMemberComponent>(grid) && HasComp<MapGridComponent>(grid) &&
               TryComp<IFFComponent>(grid, out var iff) && IsPublicSite(grid, iff, Transform(grid));
    }

    internal void RecordControlChange(EntityUid grid, ProtoId<CompanyPrototype>? previous,
        ProtoId<CompanyPrototype>? current, bool transfer)
    {
        if (_ticker.RunLevel != GameRunLevel.InRound || previous == current || !IsPublicOutpost(grid))
            return;

        var from = CompanyName(previous);
        var to = CompanyName(current);
        if (previous != null && from == null || current != null && to == null)
            return;

        if (_controlChanges.Count == MaxControlChanges)
            _controlChanges.Dequeue();
        _controlChanges.Enqueue((grid, from, to, transfer));
    }

    private string? CompanyName(ProtoId<CompanyPrototype>? company)
    {
        return company is { } id && id.Id != "None" && _prototypes.TryIndex(id, out var prototype)
            ? FormattedMessage.EscapeText(prototype.Name.ReplaceLineEndings(" "))
            : null;
    }

    private void AppendControlChanges(RoundEndTextAppendEvent ev)
    {
        if (_ticker.RunLevel != GameRunLevel.PostRound || _controlChanges.Count == 0)
            return;

        var summary = new StringBuilder();
        foreach (var (grid, previous, current, transfer) in _controlChanges)
        {
            if (!IsPublicOutpost(grid))
                continue;

            var name = FormattedMessage.EscapeText(Name(grid).ReplaceLineEndings(" "));
            if (summary.Length == 0)
                summary.Append(Loc.GetString("strategic-round-changes"));

            summary.Append('\n');
            if (previous != null && current != null)
                summary.Append(Loc.GetString(transfer ? "strategic-round-transfer" : "strategic-round-capture",
                    ("point", name), ("previous", previous), ("current", current)));
            else if (current != null)
                summary.Append(Loc.GetString("strategic-round-claim", ("point", name), ("company", current)));
            else if (previous != null)
                summary.Append(Loc.GetString("strategic-round-release", ("point", name), ("company", previous)));
        }

        if (summary.Length != 0)
            ev.AddLine(summary.ToString());
    }

    private void OnRequestMap(RequestSectorMapMessage msg, EntitySessionEventArgs args)
    {
        RaiseNetworkEvent(BuildMapState(), args.SenderSession);
    }
}
