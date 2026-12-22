using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.Examine;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC.Systems;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Content.Server.NPC.Systems;

public sealed partial class NPCCombatSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private ExamineSystem _examine = default!;
    [Dependency] private ExpeditionSquadSystem _squads = default!;
    [Dependency] private MobStateSystem _mobs = default!;

    private HashSet<EntityUid> _lane = new();
    private EntityQuery<ExpeditionSoldierComponent> _soldiers;

    private bool ObserveExpeditionTarget(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid target,
        MapId map, Vector2 position, float distance)
    {
        if (HasComp<ActorComponent>(uid) || !TryComp<HTNComponent>(uid, out var htn) ||
            !_mobs.IsAlive(target) || (MetaData(target).Flags & MetaDataFlags.InContainer) != 0 ||
            _factions.IsEntityFriendly(uid, target))
            return false;

        var board = htn.Blackboard;
        var vision = board.GetValueOrDefault<float>(board.GetVisionRadiusKey(EntityManager), EntityManager);
        if (distance > vision || !_examine.InRangeUnOccluded(uid, target, vision))
            return false;

        var now = _timing.CurTime;
        var seen = new MapCoordinates(position, map);
        var offset = position - soldier.LastKnown.Position;
        var acquired = soldier.Contact != target;
        if (acquired)
        {
            var ready = now < soldier.AlertUntil && map == soldier.LastKnown.MapId &&
                offset.LengthSquared() <= soldier.SearchDistance * soldier.SearchDistance;
            var aim = ready ? soldier.ReadyAimTime : soldier.AimTime;
            var fireAt = now + aim + (soldier.Squad?.Training.ReactionDelay ?? TimeSpan.Zero);
            if (fireAt > soldier.NextShot)
                soldier.NextShot = fireAt;
            soldier.Contact = target;
            soldier.Shots = 0;
            _squads.Callout(uid, soldier, ExpeditionCall.Contact, seen);
        }

        soldier.LastDirection = !acquired && offset.LengthSquared() > 0.01f ? Vector2.Normalize(offset) : Vector2.Zero;
        soldier.LastKnown = seen;
        soldier.AlertUntil = now + soldier.MemoryLifetime;
        return true;
    }

    private bool PrepareExpeditionShot(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid target,
        TransformComponent xform, Vector2 origin, Vector2 aim, float distance)
    {
        var now = _timing.CurTime;
        if (now < soldier.NextShot || soldier.Contact != target || HasComp<ActorComponent>(uid))
            return false;

        if (!_examine.InRangeUnOccluded(uid, target, distance + 0.1f) || _factions.IsEntityFriendly(uid, target) ||
            (MetaData(target).Flags & MetaDataFlags.InContainer) != 0)
        {
            soldier.NextShot = now + soldier.LaneRetry;
            return false;
        }

        var direction = aim - origin;
        var length = direction.Length();
        if (length < float.Epsilon)
            return false;

        var margin = soldier.LaneClearance + length * soldier.LaneSpread;
        _lane.Clear();
        _lookup.GetEntitiesIntersecting(xform.MapID, Box2.FromTwoPoints(origin, aim).Enlarged(margin), _lane,
            LookupFlags.Dynamic | LookupFlags.Approximate);
        var blocked = FriendlyInLane(uid, soldier, origin, direction / length, length);
        if (now >= soldier.NextMove && (blocked || distance < soldier.RetreatRange ||
            now >= soldier.HoldUntil && (distance > soldier.HoldRange + soldier.StepTolerance || now < soldier.ReportUntil)))
            AdjustPosition(uid, soldier, xform, origin, distance, blocked, target);

        if (blocked)
        {
            soldier.NextShot = now + soldier.LaneRetry;
            _squads.Callout(uid, soldier, ExpeditionCall.Blocked);
            return false;
        }

        if (++soldier.Shots >= soldier.BurstSize)
        {
            soldier.NextShot = now + soldier.BurstPause;
            soldier.Shots = 0;
        }

        return true;
    }

    private bool FriendlyInLane(EntityUid uid, ExpeditionSoldierComponent soldier,
        Vector2 origin, Vector2 direction, float length)
    {
        foreach (var other in _lane)
        {
            if (other == uid || !_factionQuery.TryGetComponent(other, out var faction) ||
                !_factions.IsEntityFriendly(uid, (other, faction)))
                continue;

            var delta = _transform.GetWorldPosition(other) - origin;
            var along = Vector2.Dot(delta, direction);
            if (along < 0 || along > length + soldier.LaneClearance)
                continue;

            var clearance = soldier.LaneClearance + along * soldier.LaneSpread;
            if ((delta - direction * along).LengthSquared() <= clearance * clearance)
                return true;
        }

        return false;
    }

    private void AdjustPosition(EntityUid uid, ExpeditionSoldierComponent soldier, TransformComponent xform,
        Vector2 origin, float distance, bool blocked, EntityUid target)
    {
        var now = _timing.CurTime;
        soldier.NextMove = now + soldier.MoveInterval;
        if (xform.GridUid is not { } grid)
            return;

        var contact = _transform.GetMapCoordinates(target);
        if (distance <= float.Epsilon)
            return;

        var direction = (contact.Position - origin) / distance;
        var lateral = new Vector2(-direction.Y, direction.X);
        var flank = now < soldier.ReportUntil && soldier.Report.MapId == xform.MapID &&
            distance >= soldier.RetreatRange && distance <= soldier.HoldRange + soldier.StepTolerance &&
            Vector2.DistanceSquared(soldier.Report.Position, contact.Position) <= soldier.StepDistance * soldier.StepDistance &&
            Vector2.Dot(soldier.Observer.Position - contact.Position, direction) < 0;
        if (flank && Vector2.Dot(soldier.Observer.Position - origin, lateral) > 0)
            lateral = -lateral;

        var step = flank || blocked ? Math.Min(distance, soldier.FlankDistance) : soldier.StepDistance;
        var diagonal = blocked && !flank && distance > soldier.RetreatRange + soldier.StepDistance;
        var advance = direction * Math.Clamp(distance - soldier.HoldRange, -step, step);
        if (!flank && !blocked && distance >= soldier.RetreatRange && distance <= soldier.HoldRange + soldier.StepTolerance)
            return;

        var candidates = diagonal ? 4 : flank || blocked ? 2 : 1;
        for (var i = 0; i < candidates; i++)
        {
            var side = i % 2 == 0 ? lateral : -lateral;
            var offset = flank || blocked ? side * step : advance;
            if (diagonal && i < 2)
                offset = Vector2.Normalize(side + direction) * step;
            else if (flank)
            {
                var inward = step * step / (2 * distance);
                offset = offset * MathF.Sqrt(1 - inward * inward / (step * step)) + direction * inward;
            }

            var destination = new MapCoordinates(origin + offset, xform.MapID);
            var shot = contact.Position - destination.Position;
            var range = shot.Length();
            if (range <= float.Epsilon || (blocked && FriendlyInLane(uid, soldier, destination.Position, shot / range, range)) ||
                !_interaction.InRangeUnobstructed(uid, destination, offset.Length() + 0.1f, CollisionGroup.MobMask) ||
                !_interaction.InRangeUnobstructed(destination, contact, distance + step + 0.1f,
                    CollisionGroup.Impassable | CollisionGroup.InteractImpassable) ||
                !_examine.InRangeUnOccluded(destination, contact, distance + step + 0.1f, null))
                continue;

            var steering = _steering.Register(uid, _transform.ToCoordinates(grid, destination));
            steering.DirectMove = true;
            steering.Range = soldier.StepTolerance;
            steering.InRangeMaxSpeed = 0.03f;
            steering.Status = SteeringStatus.Moving;
            if (flank)
            {
                soldier.ReportUntil = default;
                _squads.Callout(uid, soldier, ExpeditionCall.Flank);
            }
            else if (!blocked && distance > soldier.HoldRange)
                _squads.Callout(uid, soldier, ExpeditionCall.Advance);
            break;
        }
    }
}
