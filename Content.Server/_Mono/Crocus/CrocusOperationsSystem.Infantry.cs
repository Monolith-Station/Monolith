using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.Spawners.Components;
using Content.Shared.Damage;
using Content.Shared.Examine;
using Content.Shared.NPC.Systems;
using Content.Shared.Projectiles;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._Mono.Crocus;

public sealed partial class CrocusOperationsSystem
{
    [Dependency] private ExpeditionSquadSystem _squads = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ExamineSystemShared _examine = default!;

    private void Reinforce(EntityUid uid, CrocusOperationsComponent ops)
    {
        if (!TryComp<CrocusStatisticsComponent>(uid, out var stats))
            return;

        var tsf = 0;
        var pdv = 0;
        var players = EntityQueryEnumerator<CrocusDeploymentComponent, ActorComponent>();
        while (players.MoveNext(out var mob, out var deployment, out _))
        {
            if (_mob.IsDead(mob))
                continue;
            if (deployment.Team == stats.Tsf)
                tsf++;
            else if (deployment.Team == stats.Pdv)
                pdv++;
        }

        var tsfBots = 0;
        var pdvBots = 0;
        var bots = EntityQueryEnumerator<CrocusInfantryComponent>();
        while (bots.MoveNext(out var bot, out var infantry))
        {
            if (_mob.IsDead(bot))
                continue;
            if (infantry.Tsf)
                tsfBots++;
            else
                pdvBots++;
        }

        var strength = Math.Max(ops.TeamSize, Math.Max(tsf, pdv));
        Deploy(ops, ops.TsfSquad, "TsfInfantry", strength - tsf, tsfBots);
        Deploy(ops, ops.PdvSquad, "PdvInfantry", strength - pdv, pdvBots);
    }

    internal static bool NeedsSquad(CrocusOperationsComponent ops, int deficit, int deployed, int size)
    {
        return size > 0 && deployed + size <= ops.MaxSquads * size && deficit - deployed >= size / 2f;
    }

    internal void Deploy(CrocusOperationsComponent ops, EntProtoId<ExpeditionSquadSpawnerComponent> prototype,
        string job, int deficit, int deployed)
    {
        if (!_prototypes.Index(prototype).TryComp<ExpeditionSquadSpawnerComponent>(out var marker, Factory) ||
            !NeedsSquad(ops, deficit, deployed, marker.Members.Count))
            return;

        var spots = new List<Vector2i>();
        var points = EntityQueryEnumerator<SpawnPointComponent, TransformComponent>();
        while (points.MoveNext(out var uid, out var point, out var xform))
        {
            if (point.Job?.Id == job && xform.GridUid == ops.Map)
                spots.Add(_transform.GetGridOrMapTilePosition(uid, xform));
        }

        while (spots.Count > 0)
        {
            var spot = RobustRandom.PickAndTake(spots);
            if (_squads.SpawnPatrol(marker, ops.Map, spot, ops.Site.Position) is not { } squad)
                continue;

            if (squad.Patrol?.Roam is { } roam)
                roam.ObjectiveFloor = CompOrNull<TransformComponent>(ops.Target)?.MapUid ?? ops.Map;

            var workers = EntityQueryEnumerator<CrocusDockworkerComponent>();
            while (workers.MoveNext(out var worker, out _))
            {
                foreach (var member in squad.Members)
                    _factions.IgnoreEntity(member, worker);
            }
            return;
        }
    }

    private void RedirectSquads(CrocusOperationsComponent ops)
    {
        if (CompOrNull<TransformComponent>(ops.Target)?.MapUid is not { } floor)
            return;

        var bots = EntityQueryEnumerator<CrocusInfantryComponent, ExpeditionSoldierComponent>();
        while (bots.MoveNext(out _, out _, out var soldier))
        {
            if (soldier.Squad?.Patrol is { Roam: { ObjectiveFloor: not null } roam } patrol)
                roam.Redirect(patrol, ops.Site.Position, floor, Timing.CurTime);
        }
    }

    internal void RegisterDockworker(EntityUid rule, EntityUid worker)
    {
        EnsureComp<CrocusDockworkerComponent>(worker).Rule = rule;
        var bots = EntityQueryEnumerator<CrocusInfantryComponent>();
        while (bots.MoveNext(out var bot, out _))
            _factions.IgnoreEntity(bot, worker);
    }

    internal void DockworkerShot(Entity<CrocusDockworkerComponent> worker, MapCoordinates from, Vector2 delta)
    {
        if (delta.LengthSquared() <= float.Epsilon || !TryComp<CrocusOperationsComponent>(worker.Comp.Rule, out var ops))
            return;

        var direction = Vector2.Normalize(delta);
        var bots = EntityQueryEnumerator<CrocusInfantryComponent, TransformComponent>();
        while (bots.MoveNext(out var bot, out _, out var xform))
        {
            if (xform.MapID != from.MapId || !_factions.IsIgnored(bot, worker.Owner) || !_mob.IsAlive(bot))
                continue;
            var offset = _transform.GetWorldPosition(xform) - from.Position;
            var along = Vector2.Dot(offset, direction);
            if (along > 0 && along <= ops.ReturnFireRange &&
                (offset - along * direction).LengthSquared() <= ops.NearMissRadius * ops.NearMissRadius &&
                _examine.InRangeUnOccluded(bot, worker.Owner, ops.ReturnFireRange))
                ReturnFire(bot, worker.Owner);
        }
    }

    private void OnInfantryHit(Entity<CrocusInfantryComponent> infantry, ref DamageChangedEvent args)
    {
        if (!args.DamageIncreased || args.ImpactDirection == null || args.Origin is not { } source)
            return;

        var shooter = CompOrNull<ProjectileComponent>(source)?.Shooter ?? source;
        if (_factions.IsIgnored(infantry.Owner, shooter) && HasComp<CrocusDockworkerComponent>(shooter))
            ReturnFire(infantry.Owner, shooter);
    }

    private void ReturnFire(EntityUid bot, EntityUid shooter)
    {
        if (CompOrNull<ExpeditionSoldierComponent>(bot)?.Squad is not { } squad)
            return;

        foreach (var member in squad.Members)
            _factions.StopIgnoring(member, shooter);
    }
}
