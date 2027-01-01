using Content.Server.GameTicking;
using Content.Shared._Mono.Crocus;
using Content.Shared.Examine;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;

namespace Content.Server._Mono.Crocus;

public sealed partial class CrocusOperationsSystem
{
    private void OnSpawn(PlayerSpawnCompleteEvent args)
    {
        var rules = QueryActiveRules();
        if (!rules.MoveNext(out var uid, out _, out var ops, out _))
            return;

        var infantry = args.JobId is "TsfInfantry" or "PdvInfantry";
        if (!infantry && (!TryComp<CrocusCivilianComponent>(uid, out var civilians) ||
            args.JobId != _prototypes.Index(civilians.Site).Job.Id))
            return;

        if (!infantry)
            RegisterDockworker(uid, args.Mob);
        EnsureComp<CrocusObjectivesComponent>(args.Mob);
        if (infantry && ops.Target != null)
            ChatManager.DispatchServerMessage(args.Player, Orders(uid, ops));
    }

    private void OnExamined(Entity<CrocusTargetComponent> ent, ref ExaminedEvent args)
    {
        if (IsCurrent(ent, out var ops))
            args.PushText(Status(ops));
    }

    private string Orders(EntityUid uid, CrocusOperationsComponent ops)
    {
        var stats = Comp<CrocusStatisticsComponent>(uid);
        var time = ops.Deadline - Timing.CurTime;
        var task = ops.Orders.Instructions();
        return Loc.GetString("crocus-orders", ("site", Loc.GetString(ops.Site.Name)),
            ("x", (int) ops.Site.Position.X), ("y", (int) ops.Site.Position.Y), ("time", time.ToString(@"m\:ss")),
            ("orders", task), ("tsf", stats.Tsf.Score), ("pdv", stats.Pdv.Score));
    }

    private string Status(CrocusOperationsComponent ops)
    {
        if (ops.Mission == CrocusMission.Nanites)
            return Loc.GetString("crocus-shipment", ("count", ops.Delivered), ("total", ops.ShipmentSize));

        if (ops.Detonation is { } detonation && ops.OwnerTeam is { } bomber)
            return Loc.GetString("crocus-armed", ("team", Loc.GetString(bomber.Name)),
                ("time", Math.Max(0, Math.Ceiling((detonation - Timing.CurTime).TotalSeconds))));

        if (ops.Contested)
            return Loc.GetString("crocus-contested");

        if (ops.OwnerTeam is not { } team)
            return Loc.GetString(ops.Mission == CrocusMission.Demolition ? "crocus-safe" : "crocus-neutral");

        return Loc.GetString("crocus-held", ("team", Loc.GetString(team.Name)),
            ("time", (ops.HoldInterval - team.HoldTime).TotalSeconds));
    }

    protected override void AppendRoundEndText(EntityUid uid, CrocusOperationsComponent ops, GameRuleComponent rule,
        ref RoundEndTextAppendEvent args)
    {
        if (ops.Deadline == default || !TryComp<CrocusStatisticsComponent>(uid, out var stats))
            return;

        var tsf = stats.Tsf;
        var pdv = stats.Pdv;
        var result = tsf.Score == pdv.Score ? "crocus-draw" : tsf.Score > pdv.Score ? "crocus-tsf-wins" : "crocus-pdv-wins";
        args.AddLine(Loc.GetString(result, ("tsf", tsf.Score), ("pdv", pdv.Score)));
        _statistics.AppendReport(uid, args);
        _civilians.AppendReport(uid, args);
    }
}
