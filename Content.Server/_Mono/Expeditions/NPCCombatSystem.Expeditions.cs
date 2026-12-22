using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.Chat.Systems;
using Content.Server.Examine;
using Content.Server.NPC.Components;
using Content.Shared.Chat;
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

    private HashSet<EntityUid> _lane = new();
    private EntityQuery<ExpeditionSoldierComponent> _soldiers;

    internal void Callout(EntityUid uid, ExpeditionSoldierComponent soldier, List<LocId> lines)
    {
        var squad = soldier.Squad ??= new();
        if (_timing.CurTime < squad.NextCallout || lines.Count == 0)
            return;

        var index = _random.Next(lines.Count);
        if (squad.LastCallout == lines[index])
            index = (index + 1) % lines.Count;
        squad.LastCallout = lines[index];
        squad.NextCallout = _timing.CurTime + soldier.CalloutInterval;
        EntityManager.System<ChatSystem>().TrySendInGameICMessage(uid, Loc.GetString(lines[index]),
            InGameICChatType.Speak, hideChat: false, hideLog: true);
    }

    private bool PrepareExpeditionShot(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid target,
        TransformComponent xform, Vector2 origin, Vector2 aim, float distance)
    {
        var now = _timing.CurTime;
        if (now < soldier.NextShot || HasComp<ActorComponent>(uid))
            return false;

        if (!_examine.InRangeUnOccluded(uid, target, distance + 0.1f) || _factions.IsEntityFriendly(uid, target))
        {
            soldier.NextShot = now + soldier.LaneRetry;
            return false;
        }

        if (soldier.Contact != target)
        {
            soldier.Contact = target;
            soldier.Shots = 0;
            soldier.NextShot = now + soldier.AimTime;
            Callout(uid, soldier, soldier.ContactLines);
            return false;
        }

        var direction = aim - origin;
        var length = direction.Length();
        if (length < float.Epsilon)
            return false;

        direction /= length;
        var blocked = FriendlyInLane(uid, soldier, xform.MapID, origin, aim, direction, length);
        if (now >= soldier.NextMove && (blocked || distance < soldier.RetreatRange || distance > soldier.HoldRange + soldier.StepTolerance))
            AdjustPosition(uid, soldier, xform, origin, direction, distance, blocked, target);

        if (blocked)
        {
            soldier.NextShot = now + soldier.LaneRetry;
            Callout(uid, soldier, soldier.BlockedLines);
            return false;
        }

        if (++soldier.Shots >= soldier.BurstSize)
        {
            soldier.NextShot = now + soldier.BurstPause;
            soldier.Shots = 0;
        }

        return true;
    }

    private bool FriendlyInLane(EntityUid uid, ExpeditionSoldierComponent soldier, MapId map,
        Vector2 origin, Vector2 aim, Vector2 direction, float length)
    {
        var margin = soldier.LaneClearance + length * soldier.LaneSpread;
        _lane.Clear();
        _lookup.GetEntitiesIntersecting(map, Box2.FromTwoPoints(origin, aim).Enlarged(margin), _lane,
            LookupFlags.Dynamic | LookupFlags.Approximate);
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
        Vector2 origin, Vector2 direction, float distance, bool blocked, EntityUid target)
    {
        var squad = soldier.Squad ??= new();
        var now = _timing.CurTime;
        soldier.NextMove = now + soldier.MoveInterval;
        if (xform.GridUid is not { } grid || (squad.MoveUntil > now && squad.Moving != uid))
            return;

        var contact = _transform.GetMapCoordinates(target);
        var lateral = new Vector2(-direction.Y, direction.X) * soldier.StepDistance;
        var advance = direction * Math.Clamp(distance - soldier.HoldRange, -soldier.StepDistance, soldier.StepDistance);
        for (var i = 0; i < (blocked ? 2 : 1); i++)
        {
            var offset = blocked ? (i == 0 ? lateral : -lateral) : advance;
            var destination = new MapCoordinates(origin + offset, xform.MapID);
            if (!_interaction.InRangeUnobstructed(uid, destination, soldier.StepDistance + 0.1f, CollisionGroup.MobMask) ||
                !_examine.InRangeUnOccluded(destination, contact, distance + soldier.StepDistance, null))
                continue;

            var steering = _steering.Register(uid, _transform.ToCoordinates(grid, destination));
            steering.DirectMove = true;
            steering.Range = soldier.StepTolerance;
            steering.InRangeMaxSpeed = 0.03f;
            steering.Status = SteeringStatus.Moving;
            squad.Moving = uid;
            squad.MoveUntil = soldier.NextMove;
            break;
        }
    }
}
