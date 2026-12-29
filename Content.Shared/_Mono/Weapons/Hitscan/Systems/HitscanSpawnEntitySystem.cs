using Content.Shared._Crescent.ShipShields;
using Content.Shared.Damage;
using Content.Shared.Explosion.EntitySystems;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Robust.Shared.Network;

namespace Content.Shared.Weapons.Hitscan.Systems;

public sealed partial class HitscanSpawnEntitySystem : EntitySystem
{
    [Dependency] private SharedExplosionSystem _explosion = default!;
    [Dependency] private INetManager _net = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HitscanSpawnEntityComponent, HitscanRaycastFiredEvent>(OnHitscanHit, after: [ typeof(HitscanReflectSystem) ]);
    }

    private void OnHitscanHit(Entity<HitscanSpawnEntityComponent> ent, ref HitscanRaycastFiredEvent args)
    {
        if (args.Canceled)
            return;

        if (_net.IsClient)
            return;

        foreach (var hitEntity in args.HitEntities)
        {
            if (TryComp<ShipShieldComponent>(hitEntity, out var shield)){
                if (shield.Source is { } source){
                    if (HasComp<HitscanBasicDamageComponent>(ent.Owner))
                        continue;
                    var ev = new ShieldDeflectedHitscanEvent(new DamageSpecifier(), args.FromCoordinates,
                        args.ShotDirection * args.DistanceTried, ent.Comp.SpawnedEntity); //make shield register the damage of the hitscan's explosion like it does for projectiles
                    RaiseLocalEvent(source, ref ev); // raise on emitter, not shield cause our damage logic is there
                    continue;
                }
            }
            Spawn(ent.Comp.SpawnedEntity, Transform(hitEntity).Coordinates);
        }
    }
}
