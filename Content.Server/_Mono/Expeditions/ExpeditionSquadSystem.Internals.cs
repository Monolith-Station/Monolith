using Content.Server.Atmos.Components;
using Content.Server.Body.Systems;
using Content.Shared._Mono.PersonalShield;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Item.ItemToggle;
using Content.Shared.NPC;
using Content.Shared.Slippery;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private InternalsSystem _internals = default!;
    [Dependency] private SharedGasTankSystem _tanks = default!;
    [Dependency] private ToggleableClothingSystem _clothing = default!;

    private TimeSpan _checkAir;

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        if (now < _checkAir || Count<ExpeditionSoldierComponent>() == 0)
            return;
        _checkAir = TimeSpan.MaxValue;
        var query = EntityQueryEnumerator<ExpeditionSoldierComponent>();
        while (query.MoveNext(out var uid, out var soldier))
        {
            if (now >= soldier.CheckAir)
            {
                soldier.CheckAir = now + soldier.AirInterval;
                if (HasComp<ActiveNPCComponent>(uid) && !HasComp<ActorComponent>(uid) && _mobs.IsAlive(uid) &&
                    TryComp<InternalsComponent>(uid, out var internals) && _actions.CanInteract(uid, null))
                    CheckAir(uid, soldier, internals);
            }
            if (soldier.CheckAir < _checkAir)
                _checkAir = soldier.CheckAir;
        }
        if (_checkAir == TimeSpan.MaxValue)
            _checkAir = now;
    }

    internal bool CloudTile(EntityUid grid, MapGridComponent floor, Vector2i tile)
    {
        if (Count<SmokeComponent>() == 0)
            return false;
        foreach (var ent in _map.GetAnchoredEntities(grid, floor, tile))
        {
            if (TryComp<SmokeComponent>(ent, out var cloud) && (cloud.TransferRate > 0 || HasComp<SlipperyComponent>(ent)))
                return true;
        }
        return false;
    }

    internal bool BreathingSafely(EntityUid uid, ExpeditionSoldierComponent soldier, bool request)
    {
        if (!TryComp<InternalsComponent>(uid, out var internals))
            return false;
        if (request)
        {
            var now = _timing.CurTime;
            if (soldier.CloudUntil <= now)
                _checkAir = soldier.CheckAir = now;
            soldier.CloudUntil = now + soldier.AirInterval;
        }
        return _internals.AreInternalsWorking(internals) && TryComp<GasTankComponent>(internals.GasTankEntity, out var tank) &&
               Breathable(soldier, tank.Air, Math.Min(tank.Air.Pressure, tank.OutputPressure));
    }

    private void ReadyHelmet(EntityUid uid)
    {
        if (!_inventory.TryGetSlotEntity(uid, "outerClothing", out var suit))
            return;
        if (TryComp<PersonalShieldComponent>(suit, out var shield) && shield.Runtime.Offline <= 0 && shield.Runtime.Shatter <= 0)
            EntityManager.System<ItemToggleSystem>().TryActivate(suit.Value, uid, predicted: false);
        if (HasComp<PressureProtectionComponent>(suit) && TryComp<ToggleableClothingComponent>(suit, out var toggle) &&
            _clothing.GetAttachedToggleStatus(suit.Value, toggle) == ToggleableClothingAttachedStatus.NoneToggled)
        {
            RaiseLocalEvent(suit.Value, new ToggleClothingEvent { Performer = uid });
            EnableVision(uid, "head");
        }
    }

    private void CheckAir(EntityUid uid, ExpeditionSoldierComponent soldier, InternalsComponent internals)
    {
        ReadyHelmet(uid);
        if (internals.BreathTools.Count == 0)
            return;
        var air = _atmos.GetContainingMixture(uid);
        if (_timing.CurTime >= soldier.CloudUntil && air != null &&
            air.Pressure is >= Atmospherics.WarningLowPressure and <= Atmospherics.WarningHighPressure &&
            Breathable(soldier, air, air.Pressure))
        {
            if (soldier.ConnectedTank.IsValid() && internals.GasTankEntity == soldier.ConnectedTank &&
                _internals.ToggleInternals(uid, uid, false, internals))
                soldier.ConnectedTank = default;
            return;
        }
        if (internals.GasTankEntity != null)
            return;
        foreach (var item in _inventory.GetHandOrInventoryEntities(uid))
        {
            if (!TryComp<GasTankComponent>(item, out var tank) || tank.IsConnected ||
                !Breathable(soldier, tank.Air, Math.Min(tank.Air.Pressure, tank.OutputPressure)) ||
                !_tanks.ConnectToInternals((item, tank), uid))
                continue;
            soldier.ConnectedTank = item;
            break;
        }
    }

    private static bool Breathable(ExpeditionSoldierComponent soldier, GasMixture mix, float pressure)
    {
        var oxygen = mix.GetMoles(Gas.Oxygen);
        var total = mix.TotalMoles;
        return total > 0 && pressure * oxygen / total >= soldier.MinimumOxygen &&
               total - oxygen - mix.GetMoles(Gas.Nitrogen) <= total * soldier.AirContamination;
    }
}
