using System.Numerics;
using Content.Shared._Mono.ArmoredVehicle;
using Content.Shared._Mono.ArmorPiercing;
using Content.Shared.Damage;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Mono.ArmoredVehicle;

public sealed partial class VehicleBreachSystem : EntitySystem
{
    [Dependency] private ArmoredVehicleSystem _vehicle = default!;
    [Dependency] private DamageableSystem _damage = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private Dictionary<EntityUid, (Entity<ArmoredHullComponent> Hull, Vector2 Approach)> _breaches = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ArmoredHullComponent, StartCollideEvent>(OnCollision);
        SubscribeLocalEvent<PhysicsUpdateAfterSolveEvent>(AfterSolve);
    }

    private void OnCollision(Entity<ArmoredHullComponent> hull, ref StartCollideEvent args)
    {
        var target = args.OtherEntity;
        if (!_timing.InPrediction || !args.OurBody.Predict || args.OtherBody.BodyType != BodyType.Static ||
            !TryComp<ArmorThicknessComponent>(target, out var armor) || armor.PredictedBreachDamage <= 0 ||
            !_vehicle.TryGetImpact(hull.Comp, ref args, false, out var normal, out var speed) ||
            !TryComp<DamageableComponent>(target, out var body) || !body.Damage.DamageDict.ContainsKey("Structural"))
            return;

        var damage = ArmoredVehicleSystem.RamDamage(hull.Comp, hull.Comp.RamDamage * (speed * speed), true);
        if (_prototypes.Resolve(body.DamageModifierSetId, out var modifiers))
            damage = DamageSpecifier.ApplyModifierSet(damage, modifiers);

        if (body.TotalDamage + _damage.ApplyUniversalAllModifiers(damage).GetTotal() >= armor.PredictedBreachDamage)
            _breaches[target] = (hull, normal * speed);
    }

    private void AfterSolve(ref PhysicsUpdateAfterSolveEvent args)
    {
        foreach (var (target, (hull, approach)) in _breaches)
        {
            if (TerminatingOrDeleted(target) || EntityManager.IsQueuedForDeletion(target))
                continue;

            _vehicle.CarryThroughBreach(hull, target, approach);
            QueueDel(target);
        }
        _breaches.Clear();
    }
}
