using Content.Shared.Damage;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Content.Shared._Crescent.ShipShields; // Mono

namespace Content.Shared.Weapons.Hitscan.Systems;

public sealed partial class HitscanBasicDamageSystem : EntitySystem
{
    [Dependency] private DamageableSystem _damage = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HitscanBasicDamageComponent, HitscanRaycastFiredEvent>(OnHitscanHit, after: [ typeof(HitscanReflectSystem) ]);
    }

    private void OnHitscanHit(Entity<HitscanBasicDamageComponent> ent, ref HitscanRaycastFiredEvent args)
    {
        if (args.Canceled) // Mono
            return;

        var dmg = ent.Comp.Damage * _damage.UniversalHitscanDamageModifier;

        foreach (var hitEntity in args.HitEntities) // Mono edit
        {

            if(TryComp<ShipShieldComponent>(hitEntity, out var shield)){ //Mono start - separate shield damage logic
                if (shield.Source is { } source)
                {
                    var spawned = CompOrNull<HitscanSpawnEntityComponent>(ent.Owner)?.SpawnedEntity; // Mono
                    var ev = new ShieldDeflectedHitscanEvent(dmg, args.FromCoordinates, args.ShotDirection * args.DistanceTried, spawned); // Mono
                    RaiseLocalEvent(source, ref ev); // raise on emitter, not shield itself cause our damage logic is there
                    continue;
                }
            } // Mono end

            var damageDealt = _damage.TryChangeDamage(hitEntity,
                dmg,
                origin: args.Gun,
                tool: ent.Owner, // Mono - we need this
                impactDirection: args.ShotDirection, // Mono
                armorPenetration: ent.Comp.ArmorPenetration,
                ignoreResistances: ent.Comp.IgnoreResistances); // Mono - AP

            if (damageDealt == null)
                continue;

            var damageEvent = new HitscanDamageDealtEvent
            {
                Target = hitEntity, // Mono
                DamageDealt = damageDealt,
            };

            RaiseLocalEvent(ent, ref damageEvent);
        }
    }
}
