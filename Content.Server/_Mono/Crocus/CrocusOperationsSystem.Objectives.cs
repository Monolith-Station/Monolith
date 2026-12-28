using Content.Server.GameTicking;
using Content.Shared._Mono.Crocus;

namespace Content.Server._Mono.Crocus;

public sealed partial class CrocusOperationsSystem
{
    private void OnWatchObjectives(CrocusWatchObjectives msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } viewer || msg.Viewer != GetNetEntity(viewer) ||
            !HasComp<CrocusObjectivesComponent>(viewer))
            return;

        if (!msg.Open)
        {
            StopWatching(viewer);
            return;
        }

        var rules = QueryActiveRules();
        if (GameTicker.RunLevel != GameRunLevel.InRound || !rules.MoveNext(out var uid, out _, out var ops, out _))
            return;

        if (!HasComp<CrocusDeploymentComponent>(viewer))
        {
            _civilians.WatchRelief(uid, viewer);
            return;
        }

        if (ops.Viewers.Add(viewer))
            RaiseNetworkEvent(MissionUpdate(uid, ops), viewer);
    }

    private void StopWatching(EntityUid viewer)
    {
        var rules = QueryActiveRules();
        if (!rules.MoveNext(out var uid, out _, out var ops, out _))
            return;

        ops.Viewers.Remove(viewer);
        CompOrNull<CrocusCivilianComponent>(uid)?.Viewers.Remove(viewer);
    }

    private void UpdateMission(EntityUid uid, CrocusOperationsComponent ops)
    {
        if (ops.Viewers.Count == 0)
            return;

        var update = MissionUpdate(uid, ops);
        foreach (var viewer in ops.Viewers)
        {
            if (HasComp<CrocusDeploymentComponent>(viewer))
                RaiseNetworkEvent(update, viewer);
        }
    }

    private CrocusMissionUpdate MissionUpdate(EntityUid uid, CrocusOperationsComponent ops)
    {
        var stats = Comp<CrocusStatisticsComponent>(uid);
        return new CrocusMissionUpdate
        {
            Orders = ops.Orders,
            Site = ops.Target == null ? (LocId?) null : ops.Site.Name,
            Position = ops.Target == null ? default : new Vector2i((int) ops.Site.Position.X, (int) ops.Site.Position.Y),
            Deadline = ops.Deadline,
            TsfScore = stats.Tsf.Score,
            PdvScore = stats.Pdv.Score,
            Control = ops.Contested ? CrocusControl.Contested :
                ops.OwnerTeam == stats.Tsf ? CrocusControl.Tsf :
                ops.OwnerTeam == stats.Pdv ? CrocusControl.Pdv : CrocusControl.Neutral,
            NextCheck = ops.NextCheck,
            TsfHold = stats.Tsf.HoldTime,
            PdvHold = stats.Pdv.HoldTime,
            Delivered = ops.Delivered,
            Detonation = ops.Detonation,
            Destroyed = ops.Destroyed,
            Targets = ops.Target == null ? 0 : ops.Sites[ops.Mission].Count,
        };
    }
}
