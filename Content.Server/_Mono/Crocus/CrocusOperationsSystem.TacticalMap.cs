using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Content.Server.Administration.Logs;
using Content.Server._Mono.ArmoredVehicle;
using Content.Server.GameTicking;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Crocus;
using Content.Shared.Database;
using Content.Shared.Pinpointer;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Crocus;

public sealed class CrocusMapLayer(string company, EntityUid ground)
{
    public string Company = company;
    public EntityUid Ground = ground;
    public HashSet<(EntityUid Device, EntityUid Actor)> Viewers = new();
    public List<(NetUserId Author, CrocusMapMark Mark)> Marks = new();
    public int NextId;
}

public sealed partial class CrocusOperationsSystem
{
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;

    private const StationMapUiKey MapKey = StationMapUiKey.Key;
    private record struct MapViewer(NetUserId User, string Company, CrocusDeploymentComponent Deployment);

    private void InitializeTacticalMaps()
    {
        SubscribeLocalEvent<CrocusDeploymentComponent, PlayerDetachedEvent>((uid, _, _) => _ui.CloseUserUis<StationMapUiKey>(uid));
        Subs.BuiEvents<CrocusTacticalMapComponent>(MapKey, subs =>
        {
            subs.Event<CrocusMapRequest>(OnMapRequest);
            subs.Event<CrocusMapPlace>(OnMapPlace);
            subs.Event<CrocusMapErase>(OnMapErase);
            subs.Event<BoundUIClosedEvent>(OnMapClosed);
        });
    }

    public bool CanUseVehicleMap(EntityUid device, EntityUid actor)
    {
        var rules = QueryActiveRules();
        return rules.MoveNext(out _, out _, out var ops, out _) && GameTicker.RunLevel == GameRunLevel.InRound &&
            TryMapViewer(device, actor, out _) && Transform(device).MapUid is { } map &&
            TryComp<CEZMapComponent>(map, out var level) &&
            _levels.TryMapOffset((map, level), -level.Depth, out var ground) && ground.Owner == ops.Map;
    }

    private bool TryMapViewer(EntityUid device, EntityUid actor, out MapViewer viewer)
    {
        viewer = default;
        if (!TryComp<ActorComponent>(actor, out var player) || player.PlayerSession.AttachedEntity != actor ||
            !TryComp<CrocusDeploymentComponent>(actor, out var soldier) || !TryComp<CompanyComponent>(actor, out var affiliation) ||
            affiliation.CompanyName.Id is not ("TSF" or "PDV") || !_mob.IsAlive(actor) ||
            !(_hands.IsHolding(actor, device) || TryComp<ArmoredVehicleComponent>(device, out var vehicle) && vehicle.Driver == actor))
            return false;

        viewer = new MapViewer(player.PlayerSession.UserId, affiliation.CompanyName.Id, soldier);
        return true;
    }

    private void OnMapRequest(EntityUid uid, CrocusTacticalMapComponent component, CrocusMapRequest args)
    {
        var rules = QueryActiveRules();
        if (!rules.MoveNext(out _, out _, out var ops, out _) || GameTicker.RunLevel != GameRunLevel.InRound ||
            !TryMapViewer(uid, args.Actor, out var viewer) ||
            Transform(uid).MapUid is not { } map || !TryComp<CEZMapComponent>(map, out var level) ||
            !_levels.TryMapOffset((map, level), -level.Depth, out var ground) || ground.Owner != ops.Map)
            return;

        if (!ops.MapLayers.TryGetValue(viewer.Company, out var layer))
            ops.MapLayers[viewer.Company] = layer = new CrocusMapLayer(viewer.Company, ops.Map);
        if (!layer.Viewers.Add((uid, args.Actor)))
            return;

        var marks = new CrocusMapMark[layer.Marks.Count];
        for (var i = 0; i < marks.Length; i++)
        {
            var (author, mark) = layer.Marks[i];
            marks[i] = mark with { Mine = author == viewer.User };
        }
        _ui.ServerSendUiMessage(uid, MapKey, new CrocusMapSnapshot(marks), args.Actor);
    }

    private void OnMapClosed(EntityUid uid, CrocusTacticalMapComponent component, BoundUIClosedEvent args)
    {
        var rules = QueryActiveRules();
        if (!rules.MoveNext(out _, out _, out var ops, out _))
            return;

        foreach (var layer in ops.MapLayers.Values)
            layer.Viewers.Remove((uid, args.Actor));
    }

    private bool TryMapEdit(EntityUid uid, EntityUid actor, CrocusTacticalMapPrototype chart,
        [NotNullWhen(true)] out CrocusMapLayer? layer, out NetUserId user)
    {
        layer = null;
        user = default;
        var rules = QueryActiveRules();
        if (!rules.MoveNext(out _, out _, out var ops, out _) || GameTicker.RunLevel != GameRunLevel.InRound ||
            !TryMapViewer(uid, actor, out var viewer) || viewer.Deployment.NextMapEdit > Timing.CurTime ||
            !ops.MapLayers.TryGetValue(viewer.Company, out layer) || !layer.Viewers.Contains((uid, actor)))
            return false;

        user = viewer.User;
        viewer.Deployment.NextMapEdit = Timing.CurTime + chart.EditDelay;
        return true;
    }

    private void OnMapPlace(EntityUid uid, CrocusTacticalMapComponent component, CrocusMapPlace args)
    {
        var chart = _prototypes.Index(component.Chart);
        if (!TryMapEdit(uid, args.Actor, chart, out var layer, out var user) ||
            chart.MaxMarks <= 0 || chart.MaxMarksPerUser <= 0 ||
            args.Points is not { Length: > 0 } || args.Points.Length > chart.MaxStrokePoints ||
            args.Label == null || args.Label.Length > chart.MaxLabelLength || !_levels.TryMapOffset(layer.Ground, args.Level, out _))
            return;

        foreach (var point in args.Points)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !chart.Bounds.ContainsTile(point.Floored()))
                return;
        }

        var label = args.Label.Trim();
        if (args.Points.Length == 1 ? label.Length == 0 : label.Length != 0)
            return;
        foreach (var c in label)
        {
            if (char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return;
        }

        var oldest = -1;
        var count = 0;
        for (var i = 0; i < layer.Marks.Count; i++)
        {
            if (layer.Marks[i].Author != user)
                continue;
            if (oldest == -1)
                oldest = i;
            count++;
        }

        var removed = 0;
        if (count >= chart.MaxMarksPerUser || layer.Marks.Count >= chart.MaxMarks)
        {
            var index = count >= chart.MaxMarksPerUser ? oldest : 0;
            removed = layer.Marks[index].Mark.Id;
            layer.Marks.RemoveAt(index);
        }

        var mark = new CrocusMapMark(++layer.NextId, args.Level, args.Points, label);
        layer.Marks.Add((user, mark));
        if (label.Length > 0)
            _adminLog.Add(LogType.Action, LogImpact.Low,
                $"{ToPrettyString(args.Actor):actor} pinned '{label}' on {ToPrettyString(uid)} at {args.Points[0]} on level {args.Level}.");
        SendMapEdit(layer, user, mark, removed);
    }

    private void OnMapErase(EntityUid uid, CrocusTacticalMapComponent component, CrocusMapErase args)
    {
        if (!TryMapEdit(uid, args.Actor, _prototypes.Index(component.Chart), out var layer, out var user))
            return;

        for (var i = 0; i < layer.Marks.Count; i++)
        {
            var (author, mark) = layer.Marks[i];
            if (mark.Id != args.Id || author != user)
                continue;

            layer.Marks.RemoveAt(i);
            SendMapEdit(layer, user, null, mark.Id);
            return;
        }
    }

    private void SendMapEdit(CrocusMapLayer layer, NetUserId author, CrocusMapMark? mark, int removed)
    {
        var change = new CrocusMapChange(mark, removed);
        var own = mark is { } added ? new CrocusMapChange(added with { Mine = true }, removed) : change;
        foreach (var (device, actor) in layer.Viewers)
        {
            if (TryMapViewer(device, actor, out var viewer) && viewer.Company == layer.Company)
                _ui.ServerSendUiMessage(device, MapKey, viewer.User == author ? own : change, actor);
        }
    }
}
