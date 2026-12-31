using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared.Damage;
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;

namespace Content.Server.NPC.Systems;

public sealed partial class NPCCombatSystem
{
    [Dependency] private RayCastSystem _rays = default!;

    private const CollisionGroup FireBarrier = CollisionGroup.Impassable | CollisionGroup.InteractImpassable;
    [Dependency] private IPrototypeManager _barrierPrototypes = default!;
    private Func<EntityUid, bool>? _ignoreFighters;
    private List<Vector2> _nearbySquad = new();

    private void AdjustPosition(EntityUid uid, ExpeditionSoldierComponent soldier, TransformComponent xform,
        Vector2 origin, float distance, float vision, float preferred, MapCoordinates contact)
    {
        var now = _timing.CurTime;
        soldier.NextMove = now + soldier.CombatInterval;
        var assault = soldier.Assault;
        var outnumbered = false;
        var fallingBack = _squads.ShouldWithdraw(uid, soldier) || now < soldier.DefensiveUntil;
        if (!fallingBack && soldier.Threats.Count >= soldier.ForceRatio)
        {
            var enemies = 0;
            foreach (var threat in soldier.Threats)
            {
                if (threat.Until > now && threat.Position.EntityId == xform.GridUid)
                    enemies++;
            }

            if (enemies >= soldier.ForceRatio &&
                enemies >= (1 + _squads.CountSupport(uid, soldier, vision)) * soldier.ForceRatio)
            {
                outnumbered = assault != null;
                fallingBack = !outnumbered;
            }
        }
        if (fallingBack && now >= soldier.DefensiveUntil)
            soldier.DefensiveUntil = now + soldier.ManeuverInterval;
        if (!fallingBack && !soldier.LaneBlocked && soldier.Disengaged(contact, now) && distance >= soldier.RetreatRange)
        {
            if (_steeringQuery.TryGetComponent(uid, out var steering) && !_squads.SeekingRefuge(uid, soldier))
                _steering.Unregister(uid, steering);
            return;
        }
        var rush = !fallingBack && assault != null && (!outnumbered && now < soldier.PressUntil ||
            now >= soldier.EntryAt && now < soldier.EntryUntil);
        var standoff = outnumbered && !rush;
        var minimum = standoff ? Math.Max(soldier.RetreatRange, Math.Min(soldier.WithdrawRange, vision - soldier.StepTolerance)) : soldier.RetreatRange;
        if (_steeringQuery.TryGetComponent(uid, out var active))
        {
            soldier.ReconsiderAt = now + soldier.MoveInterval;
            if (active.Status == SteeringStatus.Moving && now < active.LastStuckTime + soldier.MoveInterval &&
                (!standoff || distance >= minimum || active.DirectMove && Vector2.Dot(soldier.LastStep, contact.Position - origin) < 0) &&
                (!rush || distance <= soldier.RetreatRange || Vector2.Dot(soldier.LastStep, contact.Position - origin) >
                    distance * soldier.LastStep.Length() * 0.5f) &&
                (!fallingBack || active.DirectMove && soldier.Refuge != null && soldier.RefugeUntil > now &&
                    Vector2.Dot(soldier.LastStep, contact.Position - origin) <= 0) &&
                (active.DirectMove || soldier.LaneBlocked || distance > soldier.RetreatRange ||
                 FireObstruction(uid, soldier.Contact, contact.MapId, origin, contact.Position - origin)))
                return;

            _steering.Unregister(uid, active);
        }

        if (xform.GridUid is not { } grid || distance <= float.Epsilon)
            return;

        if (fallingBack)
        {
            Withdraw(uid, soldier, grid, origin, contact, distance);
            if (soldier.Refuge != null || !soldier.LaneBlocked)
                return;
        }
        soldier.Refuge = null;

        if (!soldier.LaneBlocked && FireObstruction(uid, soldier.Contact, contact.MapId, origin, contact.Position - origin))
            soldier.LaneBlocked = true;

        var retreat = fallingBack || distance < minimum;
        if (!retreat && now < soldier.HoldUntil &&
            (!soldier.LaneBlocked || soldier.GrenadeItem.IsValid() && _squads.CanThrow(uid, soldier, out _, preparing: true)))
            return;

        var support = FindSupport(uid, soldier, contact, vision, out var busy);
        var hold = false;
        if (assault == null && busy && !retreat && !soldier.LaneBlocked)
            return;

        soldier.NextMove = now + soldier.MoveInterval;
        var direction = (contact.Position - origin) / distance;
        var side = new Vector2(-direction.Y, direction.X);
        if (soldier.ApproachBias < 0)
            side = -side;

        var step = soldier.StepDistance;
        var spread = MathF.Abs(soldier.ApproachBias);
        var reach = Math.Max(step * MathF.Sqrt(1 + spread * spread), Math.Max(soldier.FlankDistance, soldier.ReloadStep));
        var margin = reach + Math.Max(soldier.MuzzleClearance, soldier.LaneClearance + vision * soldier.LaneSpread);
        if (distance < vision)
            margin += Math.Min(vision - distance, soldier.BeyondTarget);
        _lane.Clear();
        _lookup.GetEntitiesIntersecting(xform.MapID, Box2.FromTwoPoints(origin, contact.Position).Enlarged(margin),
            _lane, LookupFlags.Dynamic | LookupFlags.Approximate);
        var blocked = soldier.LaneBlocked || FriendlyInLane(uid, soldier, origin, direction, distance);
        if (!blocked && !rush && !standoff && !retreat && support is { } buddy && soldier.Squad is { } team)
        {
            if (now >= team.ManeuverUntil)
            {
                var roll = _random.NextFloat();
                team.Maneuver = roll < soldier.FlankChance ? ExpeditionManeuver.Crossfire :
                    roll < soldier.FlankChance + soldier.HoldChance ? ExpeditionManeuver.Hold : ExpeditionManeuver.Bound;
                team.ManeuverUntil = now + soldier.ManeuverInterval;
                team.Mover = default;
                team.BoundUntil = now;
                team.FlankSide = 0;
            }

            if (team.Maneuver == ExpeditionManeuver.Crossfire && soldier.Pursue &&
                (!team.Mover.IsValid() || team.Mover == uid || !_mobs.IsAlive(team.Mover) || now >= team.BoundUntil))
            {
                if (TryFlank(uid, soldier, team, grid, origin, contact, buddy, direction, distance, vision))
                    return;
            }
            hold = team.Maneuver != ExpeditionManeuver.Bound || !soldier.Pursue || now < team.BoundUntil;
        }
        if (standoff)
            preferred = minimum;
        else if (assault != null && !retreat)
        {
            if (!rush && soldier.Squad is { Members.Count: > 1 } group && (busy || support != null))
            {
                if (now >= group.SwapAt)
                {
                    if (group.SwapAt != default)
                        group.MovingPair ^= 1;
                    group.SwapAt = now + assault.BoundTime;
                }
                hold = (group.Members.IndexOf(uid) & 1) != group.MovingPair;
            }
            if (rush || !hold && soldier.Pursue)
                preferred = soldier.RetreatRange + soldier.StepTolerance;
        }
        var exposed = ExposedPosition(soldier, grid, origin);
        var covered = !exposed && TryCover(soldier, origin, contact, direction, out _);
        if (!rush && !blocked && !retreat && covered && (hold || distance <= preferred || !soldier.Pursue))
            return;

        var mobile = assault != null && (!covered || rush);
        var best = blocked || exposed ? float.NegativeInfinity : Value(distance, covered) + soldier.StepTolerance;
        var move = Vector2.Zero;
        var close = fallingBack ? -step : Math.Clamp(distance - preferred, -step, step);
        var forward = retreat ? -direction : direction;
        var sweep = Math.Min(distance, soldier.FlankDistance);
        var inward = sweep * sweep / (2 * distance);
        var across = side * MathF.Sqrt(sweep * sweep - inward * inward);
        var peek = soldier.StepTolerance + soldier.PathClearance;
        ReadOnlySpan<Vector2> options = stackalloc Vector2[]
        {
            direction * close + side * (MathF.Abs(close) * spread),
            direction * close,
            Vector2.Normalize(forward + side) * step,
            Vector2.Normalize(forward - side) * step,
            direction * inward + across,
            direction * inward - across,
            side * soldier.ReloadStep,
            -side * soldier.ReloadStep,
            side * peek,
            -side * peek,
            blocked ? (side - direction) * peek : Vector2.Zero,
            blocked ? (-side - direction) * peek : Vector2.Zero,
            blocked && !fallingBack ? (side + direction) * peek : Vector2.Zero,
            blocked && !fallingBack ? (-side + direction) * peek : Vector2.Zero,
        };

        foreach (var offset in options)
        {
            var travel = offset.Length();
            if (travel <= soldier.StepTolerance || !retreat && !blocked && now < soldier.ReconsiderAt &&
                Vector2.Dot(soldier.LastStep, offset) < 0)
                continue;

            var candidate = origin + offset;
            var shot = contact.Position - candidate;
            var range = shot.Length();
            if (range <= float.Epsilon || range > vision || fallingBack && range < distance ||
                !blocked && range < soldier.RetreatRange && range <= distance)
                continue;

            var aim = shot / range;
            var cost = travel * soldier.MoveCost;
            if (mobile || blocked || exposed)
            {
                if (!blocked && ExposedPosition(soldier, grid, candidate) || !TryComp<MapGridComponent>(grid, out var floor) ||
                    !_map.TryGetTileRef(grid, floor, candidate, out var tile) || tile.Tile.IsEmpty)
                    continue;
            }
            if (mobile)
            {
                var lateral = MathF.Abs(Vector2.Dot(offset, side));
                var progress = rush ? Math.Max(0, distance - range) :
                    standoff && retreat ? Math.Max(0, range - distance) : lateral;
                cost -= assault!.LateralValue * Math.Min(1, progress / step);
            }
            if (Value(range, true) - cost <= best || !CanStep(soldier, contact.MapId, origin, offset) ||
                FriendlyInLane(uid, soldier, candidate, aim, range, blocked ? soldier.MuzzleClearance : soldier.PositionSpacing) ||
                FireObstruction(uid, soldier.Contact, contact.MapId, candidate, shot) ||
                blocked && ClipsCover(uid, soldier, soldier.Contact, contact.MapId, candidate, shot))
                continue;

            var score = Value(range, TryCover(soldier, candidate, contact, aim, out _)) - cost;
            if (score <= best || !_examine.InRangeUnOccluded(new MapCoordinates(candidate, contact.MapId), contact, vision, null))
                continue;

            best = score;
            move = offset;
        }

        if (move == Vector2.Zero)
        {
            if (!blocked || fallingBack || now < soldier.NextDetour)
                return;

            soldier.NextDetour = now + soldier.DetourRetry;
            if (soldier.Squad is { } squad && TrySpread(uid, soldier, squad, grid, origin, contact, direction, side))
                return;

            var barrier = _rays.CastRayClosest(contact.MapId, origin, contact.Position - origin,
                new QueryFilter { MaskBits = (int) FireBarrier });
            if (barrier.Hit)
            {
                var approach = Math.Clamp(distance * barrier.Results[0].Fraction - soldier.PathClearance * 2, 0, step);
                var around = side * soldier.FlankDistance * 2;
                if (TryBypass(direction * approach + around) || TryBypass(direction * approach - around))
                    return;
            }
            else
            {
                var advance = Math.Min(distance - soldier.RetreatRange, step + soldier.PositionSpacing);
                if (advance > soldier.StepTolerance && TryBypass(direction * advance))
                    return;
                if (distance <= soldier.RetreatRange && !ClipsCover(uid, soldier, soldier.Contact, contact.MapId, origin, contact.Position - origin) &&
                    !FireObstruction(uid, soldier.Contact, contact.MapId, origin, contact.Position - origin))
                    return;
            }

            var route = _steering.Register(uid, _transform.ToCoordinates(grid, contact));
            route.DirectMove = false;
            route.ArriveOnLineOfSight = false;
            route.Range = soldier.StepTolerance;
            route.RepathRange = Math.Min(route.RepathRange, Math.Max(route.Range, distance - route.Range));
            route.InRangeMaxSpeed = 0.03f;
            route.Status = SteeringStatus.Moving;
            return;
        }

        CommitStep(uid, soldier, grid, origin, move, contact.MapId);
        if (blocked || retreat)
            return;

        if (Vector2.Dot(move, direction) > soldier.StepTolerance)
        {
            if (assault == null && support != null && soldier.Squad is { Maneuver: ExpeditionManeuver.Bound } bounding)
            {
                bounding.BoundUntil = now + soldier.MoveInterval;
                soldier.HoldUntil = bounding.BoundUntil + soldier.MoveInterval;
            }
            _squads.Callout(uid, soldier, ExpeditionCall.Advance);
        }

        bool TryBypass(Vector2 offset)
        {
            var candidate = origin + offset;
            var shot = contact.Position - candidate;
            var range = shot.Length();
            if (range > vision || range < soldier.RetreatRange || !CanStep(soldier, contact.MapId, origin, offset) ||
                !_examine.InRangeUnOccluded(new MapCoordinates(candidate, contact.MapId), contact, vision, null) ||
                BlockedShot(uid, soldier, soldier.Contact, contact.MapId, candidate, shot, range, soldier.PositionSpacing))
                return false;

            CommitStep(uid, soldier, grid, origin, offset, contact.MapId);
            return true;
        }

        float Value(float range, bool cover)
        {
            var excess = hold ? 0 : Math.Max(0, range - preferred);
            var crowding = Math.Max(0, minimum - range);
            return (cover ? soldier.CoverValue : 0) - excess - crowding;
        }
    }

    internal bool ExposedPosition(ExpeditionSoldierComponent soldier, EntityUid grid, Vector2 position)
    {
        return _timing.CurTime < soldier.AvoidUntil && soldier.ExposedAt is { } point && point.EntityId == grid &&
               Vector2.DistanceSquared(position, _transform.ToMapCoordinates(point).Position) < soldier.ReloadStep * soldier.ReloadStep;
    }

    internal void Withdraw(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid grid, Vector2 origin,
        MapCoordinates threat, float distance)
    {
        soldier.NextMove = _timing.CurTime + soldier.MoveInterval;
        if (!TryComp<MapGridComponent>(grid, out var floor))
            return;

        if (soldier.Refuge is { } refuge && refuge.EntityId == grid && soldier.RefugeUntil > _timing.CurTime)
        {
            var goal = _transform.ToMapCoordinates(refuge).Position;
            var remaining = goal - origin;
            if (remaining.LengthSquared() > soldier.StepTolerance * soldier.StepTolerance &&
                Reachable(origin, remaining) && Sheltered(goal))
            {
                CommitStep(uid, soldier, grid, origin, remaining, threat.MapId);
                return;
            }
        }
        soldier.Refuge = null;
        var away = (origin - threat.Position) / distance;
        var side = new Vector2(-away.Y, away.X);
        if (soldier.ApproachBias < 0)
            side = -side;
        ReadOnlySpan<Vector2> options =
        [
            away, Vector2.Normalize(away + side), Vector2.Normalize(away - side), side, -side,
        ];
        var best = Vector2.Zero;
        var destination = origin;
        var farthest = distance;
        foreach (var direction in options)
        {
            for (var i = 1; i <= 3; i++)
            {
                var step = direction * (i * soldier.ReloadStep);
                var candidate = origin + step;
                if (!Reachable(origin, step))
                    break;

                if (Sheltered(candidate))
                {
                    best = step;
                    destination = candidate;
                    goto Found;
                }

                var range = Vector2.Distance(candidate, threat.Position);
                if (distance < soldier.WithdrawRange && range > farthest + soldier.StepTolerance)
                {
                    best = step;
                    destination = candidate;
                    farthest = range;
                }
            }
        }

        for (var i = 1; i <= 3; i++)
        {
            var back = away * (i * soldier.ReloadStep);
            if (!Reachable(origin, back))
                break;
            for (var sign = -1; sign <= 1; sign += 2)
            {
                var turn = side * (sign * soldier.ReloadStep);
                var candidate = origin + back + turn;
                if (!Reachable(origin + back, turn) || !Sheltered(candidate))
                    continue;
                best = back;
                destination = candidate;
                goto Found;
            }
        }

        Found:
        if (best == Vector2.Zero)
            return;

        var now = _timing.CurTime;
        soldier.DisengagedFrom = threat;
        soldier.DisengagedUntil = now + soldier.MemoryLifetime + soldier.ManeuverInterval;
        soldier.FiringPosition = null;
        if (soldier.Squad?.Patrol is { } patrol)
            patrol.Disengage(_transform.ToCoordinates(grid, threat), now, soldier);
        soldier.Refuge = _transform.ToCoordinates(grid, new MapCoordinates(destination, threat.MapId));
        soldier.RefugeUntil = _timing.CurTime + soldier.ThreatMemory;
        CommitStep(uid, soldier, grid, origin, best, threat.MapId);

        bool Reachable(Vector2 start, Vector2 step)
        {
            return _map.TryGetTileRef(grid, floor, start + step, out var tile) && !tile.Tile.IsEmpty &&
                   _map.TryGetTileRef(grid, floor, start + step * 0.5f, out var midpoint) && !midpoint.Tile.IsEmpty &&
                   CanStep(soldier, threat.MapId, start, step);
        }

        bool Sheltered(Vector2 point)
        {
            if (!Obstructed(threat.MapId, point, threat.Position - point, FireBarrier) ||
                _examine.InRangeUnOccluded(new MapCoordinates(point, threat.MapId), threat,
                    Vector2.Distance(point, threat.Position) + soldier.StepTolerance, null))
                return false;
            foreach (var other in soldier.Threats)
            {
                if (other.Enemy == soldier.Contact || other.Until <= _timing.CurTime || other.Position.EntityId != grid)
                    continue;
                var offset = _transform.ToMapCoordinates(other.Position).Position - point;
                if (!Obstructed(threat.MapId, point, offset, FireBarrier))
                    return false;
            }
            return true;
        }
    }

    internal bool FindSearchAngle(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid grid, out MapCoordinates goal)
    {
        goal = default;
        var contact = soldier.LastKnown;
        var origin = _transform.GetWorldPosition(uid);
        var delta = contact.Position - origin;
        if (!TryComp<MapGridComponent>(grid, out var floor) || !TryComp<HTNComponent>(uid, out var htn) ||
            delta.LengthSquared() < soldier.StepTolerance * soldier.StepTolerance)
            return false;

        var vision = VisionRadius(uid, htn.Blackboard, out _);
        var direction = Vector2.Normalize(delta);
        var side = new Vector2(-direction.Y, direction.X);
        var preference = soldier.ApproachBias < 0 ? -1 : 1;
        if (soldier.Squad is { } squad)
        {
            foreach (var member in squad.Members)
            {
                if (member == uid || !_soldiers.TryGetComponent(member, out var other) || !_mobs.IsAlive(member) ||
                    other.Search != ExpeditionSearch.Angle || !other.LastKnown.InRange(contact, soldier.FlankDistance) ||
                    !_examine.InRangeUnOccluded(uid, member, vision))
                    continue;
                if (!soldier.Pursue)
                    return false;
                preference = -other.SearchSide;
                break;
            }
        }

        foreach (var stride in (ReadOnlySpan<float>)[soldier.FlankDistance, soldier.FlankDistance * 2, soldier.ReloadStep, soldier.StepTolerance + soldier.PathClearance])
        {
            foreach (var sign in (ReadOnlySpan<int>)[preference, -preference])
            {
                var offset = side * (stride * sign);
                var point = origin + offset;
                var shot = contact.Position - point;
                var range = shot.Length();
                if (range <= vision && range > soldier.StepTolerance && !ExposedPosition(soldier, grid, point) &&
                    _map.TryGetTileRef(grid, floor, point, out var tile) && !tile.Tile.IsEmpty &&
                    _map.TryGetTileRef(grid, floor, origin + offset * 0.5f, out var mid) && !mid.Tile.IsEmpty &&
                    CanStep(soldier, contact.MapId, origin, offset) &&
                    !BlockedShot(uid, soldier, default, contact.MapId, point, shot, range, soldier.PositionSpacing, firing: true) &&
                    _examine.InRangeUnOccluded(new MapCoordinates(point, contact.MapId), contact, vision, null))
                {
                    goal = new MapCoordinates(point, contact.MapId);
                    soldier.SearchSide = sign;
                    return true;
                }
            }
        }
        return false;
    }

    private bool TryFlank(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionSquad squad, EntityUid grid,
        Vector2 origin, MapCoordinates contact, Vector2 buddy, Vector2 direction, float distance, float vision)
    {
        var baseline = contact.Position - buddy;
        if (baseline.LengthSquared() <= float.Epsilon || !TryComp<MapGridComponent>(grid, out var floor))
            return false;

        var sight = Vector2.Normalize(baseline);
        var alignment = Vector2.Dot(direction, sight);
        var angle = MathF.Acos(Math.Clamp(alignment, -1, 1));
        var remaining = float.DegreesToRadians(soldier.FlankAngle) - angle;
        if (remaining * distance <= soldier.StepTolerance)
            return false;

        var lateral = new Vector2(-direction.Y, direction.X);
        var continuing = squad.Mover == uid && _timing.CurTime < squad.BoundUntil;
        var side = continuing ? squad.FlankSide : Vector2.Dot(origin - buddy, lateral) < 0 ? -1 : 1;
        for (var attempt = 0; attempt < (continuing ? 1 : 2); attempt++, side = -side)
        {
            var stride = Math.Min(soldier.FlankDistance, distance * remaining);
            while (stride > Math.Max(soldier.StepTolerance, float.Epsilon))
            {
                var turn = stride / distance;
                var offset = distance * (direction * (1 - MathF.Cos(turn)) + lateral * (side * MathF.Sin(turn)));
                stride *= 0.5f;
                var candidate = origin + offset;
                var shot = contact.Position - candidate;
                var aim = shot / distance;
                if (Vector2.Dot(aim, sight) >= alignment || ExposedPosition(soldier, grid, candidate) ||
                    !_map.TryGetTileRef(grid, floor, candidate, out var tile) || tile.Tile.IsEmpty ||
                    !_map.TryGetTileRef(grid, floor, origin + offset * 0.5f, out var midpoint) || midpoint.Tile.IsEmpty ||
                    !CanStep(soldier, contact.MapId, origin, offset) ||
                    FriendlyInLane(uid, soldier, candidate, aim, distance, soldier.PositionSpacing) ||
                    FireObstruction(uid, soldier.Contact, contact.MapId, candidate, shot) ||
                    !_examine.InRangeUnOccluded(new MapCoordinates(candidate, contact.MapId), contact, vision, null))
                    continue;

                squad.Mover = uid;
                squad.FlankSide = side;
                squad.BoundUntil = _timing.CurTime + soldier.MoveInterval + soldier.CombatInterval;
                CommitStep(uid, soldier, grid, origin, offset, contact.MapId);
                if (!continuing)
                    _squads.Callout(uid, soldier, ExpeditionCall.Flank);
                return true;
            }
        }
        return false;
    }

    private bool TrySpread(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionSquad squad, EntityUid grid,
        Vector2 origin, MapCoordinates contact, Vector2 direction, Vector2 side)
    {
        var spacing = soldier.PositionSpacing;
        var separation = spacing * spacing;
        _nearbySquad.Clear();
        foreach (var member in squad.Members)
        {
            if (member == uid || !_xformQuery.TryGetComponent(member, out var other) || other.GridUid != grid ||
                !_mobs.IsAlive(member) || !_examine.InRangeUnOccluded(uid, member, spacing * 2))
                continue;

            _nearbySquad.Add(_transform.GetWorldPosition(other));
        }

        var best = Clearance(origin);
        if (best >= separation)
            return false;

        var away = -direction;
        ReadOnlySpan<Vector2> options = stackalloc Vector2[]
        {
            away,
            Vector2.Normalize(away + side),
            Vector2.Normalize(away - side),
            side,
            -side,
        };
        var move = Vector2.Zero;
        foreach (var option in options)
        {
            var offset = option * spacing;
            var candidate = origin + offset;
            var gap = Clearance(candidate);
            if (gap <= best || !CanStep(soldier, contact.MapId, origin, offset))
                continue;

            best = gap;
            move = offset;
            if (gap >= separation)
                break;
        }

        if (move == Vector2.Zero)
            return false;

        CommitStep(uid, soldier, grid, origin, move, contact.MapId);
        return true;

        float Clearance(Vector2 position)
        {
            var closest = separation;
            foreach (var point in _nearbySquad)
                closest = Math.Min(closest, Vector2.DistanceSquared(position, point));
            return closest;
        }
    }

    private Vector2? FindSupport(EntityUid uid, ExpeditionSoldierComponent soldier, MapCoordinates contact,
        float vision, out bool busy)
    {
        busy = false;
        var now = _timing.CurTime;
        if (soldier.Squad is not { } squad)
            return null;

        Vector2? support = null;
        foreach (var other in squad.Members)
        {
            if (other == uid || !_soldiers.TryGetComponent(other, out var ally) || !_mobs.IsAlive(other) ||
                !ally.Contact.IsValid() ||
                !ally.LastKnown.InRange(contact, soldier.FlankDistance) || !_examine.InRangeUnOccluded(uid, other, vision))
                continue;

            if (now < ally.ReloadEnd || _steeringQuery.TryGetComponent(other, out var step) && step.Status == SteeringStatus.Moving)
            {
                busy = true;
                continue;
            }
            if (ally.LaneBlocked)
                continue;

            support ??= _transform.GetWorldPosition(other);
        }
        if (support != null)
            busy = false;
        else if (busy)
            return null;
        else if (now < soldier.ReportUntil && soldier.Report.InRange(contact, soldier.StepDistance) &&
            soldier.Observer.MapId == contact.MapId)
            return soldier.Observer.Position;
        return support;
    }

    private bool ClipsCover(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid target, MapId map,
        Vector2 origin, Vector2 offset)
    {
        var edge = Vector2.Normalize(new Vector2(-offset.Y, offset.X)) * soldier.ShotRadius;
        return FireObstruction(uid, target, map, origin + edge, offset) ||
               FireObstruction(uid, target, map, origin - edge, offset);
    }

    private bool FireObstruction(EntityUid uid, EntityUid target, MapId map, Vector2 origin, Vector2 offset)
    {
        var hits = _rays.CastRay(map, origin, offset, new QueryFilter
        {
            MaskBits = (int) (CollisionGroup.Impassable | CollisionGroup.BulletImpassable),
            IsIgnored = _ignoreFighters ??= _factionQuery.HasComponent,
        });
        var barrier = EntityUid.Invalid;
        foreach (var hit in hits.Results)
        {
            var other = hit.Entity;
            if (other == uid || other == target)
                continue;
            if (_requireTargetQuery.TryGetComponent(other, out var required) &&
                _targeting.ShouldPassThrough((other, required), uid, false, uid))
                continue;
            if (other == barrier)
                continue;
            if (barrier.IsValid() || !target.IsValid() || !_soldiers.TryGetComponent(uid, out var soldier) ||
                !CanBreakCover(uid, soldier, other))
                return true;
            barrier = other;
        }
        return false;
    }

    private bool CanBreakCover(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid obstacle)
    {
        if (soldier.BreakSeconds <= 0 || !Transform(obstacle).Anchored ||
            !_destructible.TryGetDestroyedAt(obstacle, out var threshold) || threshold.Value.Float() > soldier.BreakDamage ||
            !TryComp<DamageableComponent>(obstacle, out var health) || !_gun.TryGetGun(uid, out var gun) || gun.Comp.FireRateModified <= 0)
            return false;

        var damage = _gun.GetNextDamage((gun, gun.Comp));
        if (health.DamageModifierSetId is { } id)
            damage = DamageSpecifier.ApplyModifierSet(damage, _barrierPrototypes.Index(id));
        var perShot = 0f;
        foreach (var (type, amount) in damage.DamageDict)
        {
            if (health.Damage.DamageDict.ContainsKey(type))
                perShot += amount.Float();
        }
        var remaining = (threshold.Value - health.TotalDamage).Float();
        if (perShot <= 0 || remaining <= 0)
            return false;
        var shots = MathF.Ceiling(remaining / perShot);
        if (shots > gun.Comp.FireRateModified * soldier.BreakSeconds)
            return false;
        var ammo = new GetAmmoCountEvent();
        RaiseLocalEvent(gun.Owner, ref ammo);
        return ammo.Count >= shots;
    }

    private bool Obstructed(MapId map, Vector2 origin, Vector2 offset, CollisionGroup mask)
    {
        return _rays.CastRayClosest(map, origin, offset, new QueryFilter { MaskBits = (int) mask }).Hit;
    }

    private bool CanStep(ExpeditionSoldierComponent soldier, MapId map, Vector2 origin, Vector2 offset)
    {
        var edge = Vector2.Normalize(new Vector2(-offset.Y, offset.X)) * soldier.PathClearance;
        return !Obstructed(map, origin, offset, CollisionGroup.MobMask) &&
               !Obstructed(map, origin + edge, offset, CollisionGroup.MobMask) &&
               !Obstructed(map, origin - edge, offset, CollisionGroup.MobMask);
    }

    private bool TryCover(ExpeditionSoldierComponent soldier, Vector2 origin, MapCoordinates contact,
        Vector2 direction, out Vector2 offset)
    {
        offset = new Vector2(-direction.Y, direction.X) * soldier.ReloadStep;
        if (soldier.ApproachBias < 0)
            offset = -offset;

        for (var i = 0; i < 2; i++, offset = -offset)
        {
            var position = origin + offset;
            var shot = contact.Position - position;
            var ray = _rays.CastRayClosest(contact.MapId, position, Vector2.Normalize(shot) * soldier.ReloadStep,
                new QueryFilter { MaskBits = (int) FireBarrier });
            if (ray.Hit && _physicsQuery.TryGetComponent(ray.Results[0].Entity, out var body) &&
                (body.CollisionLayer & (int) (CollisionGroup.Impassable | CollisionGroup.BulletImpassable)) != 0 &&
                CanStep(soldier, contact.MapId, origin, offset))
                return true;
        }

        return false;
    }

    public void StepDuringReload(EntityUid uid, ExpeditionSoldierComponent soldier)
    {
        soldier.FiringPosition = null;
        var xform = Transform(uid);
        if (xform.GridUid is not { } grid || soldier.AlertUntil <= _timing.CurTime ||
            soldier.LastKnown.MapId != xform.MapID || soldier.ReloadStep <= soldier.StepTolerance)
            return;

        var origin = _transform.GetWorldPosition(xform);
        var aim = soldier.LastKnown.Position - origin;
        if (aim.LengthSquared() <= float.Epsilon || Obstructed(xform.MapID, origin, aim, FireBarrier) ||
            !TryCover(soldier, origin, soldier.LastKnown, Vector2.Normalize(aim), out var offset))
            return;

        soldier.FiringPosition = new MapCoordinates(origin, xform.MapID);
        CommitStep(uid, soldier, grid, origin, offset, xform.MapID);
    }

    private void CommitStep(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid grid, Vector2 origin,
        Vector2 offset, MapId map)
    {
        soldier.LastStep = offset;
        soldier.ReconsiderAt = _timing.CurTime + soldier.MoveInterval;
        soldier.NextMove = _timing.CurTime + soldier.CombatInterval;
        var destination = new MapCoordinates(origin + offset, map);
        var steering = _steering.Register(uid, _transform.ToCoordinates(grid, destination));
        steering.DirectMove = true;
        steering.ArriveOnLineOfSight = false;
        steering.Range = soldier.StepTolerance;
        steering.InRangeMaxSpeed = 0.03f;
        steering.Status = SteeringStatus.Moving;
    }
}
