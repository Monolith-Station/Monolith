using System.Linq;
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

    private const int MaxControlChanges = 128;
    private const int MaxSectionLength = 8192;
    private Dictionary<EntityUid, (ProtoId<CompanyPrototype>? Start, ProtoId<CompanyPrototype>? End, int Count)> _turnovers = new();
    private Queue<(EntityUid Grid, TimeSpan Time, string? Previous, string? Current, bool Transfer)> _controlChanges = new();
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
        EntityManager.System<Depot.StrategicDepotSystem>().SetOutpostControl(outpost.Comp, control, owner);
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
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _controlChanges.Clear();
            _turnovers.Clear();
        });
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

        _turnovers[grid] = _turnovers.TryGetValue(grid, out var totals)
            ? (totals.Start, current, totals.Count + 1)
            : (previous, current, 1);
        if (_controlChanges.Count == MaxControlChanges)
            _controlChanges.Dequeue();
        _controlChanges.Enqueue((grid, _ticker.RoundDuration(), from, to, transfer));
    }

    private string? CompanyName(ProtoId<CompanyPrototype>? company)
    {
        return company is { } id && id.Id != "None" && _prototypes.TryIndex(id, out var prototype)
            ? $"[color={prototype.Color.ToHex()}]{EscapeLabel(prototype.Name)}[/color]"
            : null;
    }

    private static string EscapeLabel(string label)
    {
        if (label.Length > 80)
            label = label[..(char.IsHighSurrogate(label[79]) ? 79 : 80)];
        return FormattedMessage.EscapeText(label.ReplaceLineEndings(" "));
    }

    private void AppendControlChanges(RoundEndTextAppendEvent ev)
    {
        if (_ticker.RunLevel != GameRunLevel.PostRound || _turnovers.Count == 0)
            return;

        var names = new Dictionary<EntityUid, string>();
        var summary = new StringBuilder();
        var unclaimed = Loc.GetString("strategic-round-unclaimed");
        var total = 0;
        var changed = 0;
        var shown = 0;
        foreach (var (grid, (start, end, count)) in _turnovers)
        {
            if (!IsPublicOutpost(grid))
                continue;

            var name = EscapeLabel(Name(grid));
            names.Add(grid, name);
            total += count;
            if (start == end)
                continue;

            changed++;
            var line = Loc.GetString("strategic-round-result", ("point", name),
                ("previous", CompanyName(start) ?? unclaimed), ("current", CompanyName(end) ?? unclaimed));
            if (summary.Length + line.Length + 1 > MaxSectionLength)
                continue;

            summary.Append(line).Append('\n');
            shown++;
        }

        if (total == 0)
            return;

        if (changed == 0)
            summary.Append(Loc.GetString("strategic-round-unchanged")).Append('\n');
        else if (shown < changed)
            summary.Append(Loc.GetString("strategic-round-more", ("count", changed - shown))).Append('\n');

        var timeline = new Stack<string>();
        var length = 0;
        foreach (var (grid, time, previous, current, transfer) in _controlChanges.Reverse())
        {
            if (!names.TryGetValue(grid, out var name))
                continue;

            var message = previous != null && current != null
                ? Loc.GetString(transfer ? "strategic-round-transfer" : "strategic-round-capture",
                    ("point", name), ("previous", previous), ("current", current))
                : Loc.GetString(current != null ? "strategic-round-claim" : "strategic-round-release",
                    ("point", name), ("company", current ?? previous!));
            var line = $"{(int) time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}  {message}";
            length += line.Length + 1;
            if (length > MaxSectionLength)
                break;
            timeline.Push(line);
        }

        summary.Append('\n').Append(Loc.GetString("strategic-round-changes"));
        if (timeline.Count < total)
            summary.Append('\n').Append(Loc.GetString("strategic-round-earlier", ("count", total - timeline.Count)));
        foreach (var line in timeline)
            summary.Append('\n').Append(line);
        ev.OutpostChanges = summary.ToString();
    }

    private void OnRequestMap(RequestSectorMapMessage msg, EntitySessionEventArgs args)
    {
        RaiseNetworkEvent(BuildMapState(), args.SenderSession);
    }
}
