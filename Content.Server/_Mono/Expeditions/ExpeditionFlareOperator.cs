using System.Numerics;
using Content.Server.GameTicking;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Shared.Hands.Components;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionFlareOperator : ExpeditionOperator
{
    [Dependency] private IEntityManager _entities = default!;

    [DataField(required: true)]
    public TimeSpan Interval;

    [DataField(required: true)]
    public float MinRange;

    protected override bool CanPlan(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        return _entities.System<ExpeditionSquadSystem>().TryFlare(uid, this, false);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        return _entities.System<ExpeditionSquadSystem>().TryFlare(uid, this, true)
            ? HTNOperatorStatus.Finished : HTNOperatorStatus.Failed;
    }
}

public sealed partial class ExpeditionSquadSystem
{
    internal bool TryFlare(EntityUid uid, ExpeditionFlareOperator settings, bool act)
    {
        var now = _timing.CurTime;
        if (!TryComp<ExpeditionSoldierComponent>(uid, out var soldier) || !soldier.FlareItem.IsValid() ||
            soldier.Senses is not { } senses || now >= soldier.AlertUntil || now < soldier.NextFlare ||
            now < soldier.Squad?.NextFlare || now < soldier.UnderFireUntil || soldier.Rescue != null ||
            soldier.Breach != null || HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) || Blinded(uid) ||
            !TryComp<HandsComponent>(uid, out var hands) || hands.NextThrowTime > now ||
            Transform(uid) is not { MapUid: { } map, GridUid: { } grid } ||
            !TryComp<LightCycleComponent>(map, out var cycle) || !cycle.Enabled || !TryComp<MapGridComponent>(grid, out var floor))
            return false;

        var here = _transform.GetMapCoordinates(uid);
        var delta = soldier.LastKnown.Position - here.Position;
        if (soldier.LastKnown.MapId != here.MapId || delta.LengthSquared() < settings.MinRange * settings.MinRange)
            return false;

        var time = EntityManager.System<GameTicker>().RoundDuration() + cycle.Offset - _meta.GetPauseTime(map);
        if (SharedLightCycleSystem.CalculateLightLevel(cycle, (float) time.TotalSeconds) >= senses.Twilight)
            return false;

        if (delta.LengthSquared() > hands.ThrowRange * hands.ThrowRange)
            delta = Vector2.Normalize(delta) * hands.ThrowRange;
        var landing = new MapCoordinates(here.Position + delta, here.MapId);
        var item = soldier.FlareItem;
        if (!InRig(uid, soldier, item) || !_map.TryGetTileRef(grid, floor, landing.Position, out var tile) || tile.Tile.IsEmpty ||
            _turf.IsTileBlocked(tile, CollisionGroup.ThrownItem) || !ThrowLane(here, delta, soldier.ThrowMargin, soldier.LastEnemy) ||
            IsLit(landing, senses))
        {
            soldier.NextFlare = now + senses.LightInterval;
            return false;
        }
        if (!act)
            return true;

        soldier.NextFlare = now + settings.Interval;
        if (!TakeEquipment(uid, soldier, item))
            return false;
        if (!_hands.CanDrop(uid, item) || !_actions.CanThrow(uid, item) || !_interaction.UseInHandInteraction(uid, item))
        {
            ReturnEquipment(uid, soldier, item);
            return false;
        }
        soldier.FlareItem = default;
        if (!_hands.ThrowHeldItem(uid, _transform.ToCoordinates(grid, landing)))
        {
            _hands.TryDrop(uid, item);
            return false;
        }
        if (soldier.Squad is { } squad)
            squad.NextFlare = now + settings.Interval;
        return true;
    }
}
