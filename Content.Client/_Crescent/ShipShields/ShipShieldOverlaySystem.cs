// Mono Start
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.SpaceArtillery;
using Content.Shared.Projectiles;
using Robust.Shared.Physics.Events;
// Mono End
using Robust.Client.Graphics;
using Robust.Shared.Prototypes;

namespace Content.Client._Crescent.ShipShields;

public sealed partial class ShipShieldOverlaySystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlayManager = default!;
    [Dependency] private IPrototypeManager _prototypeManager = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlayManager.AddOverlay(new ShipShieldOverlay(EntityManager, _prototypeManager)); // Mono
        SubscribeLocalEvent<ShipShieldVisualsComponent, PreventCollideEvent>(OnPreventCollide); // Mono
    }

    // Mono
    private void OnPreventCollide(Entity<ShipShieldVisualsComponent> ent, ref PreventCollideEvent args)
    {
        if (!HasComp<ShipWeaponProjectileComponent>(args.OtherEntity) ||
            !TryComp<ProjectileComponent>(args.OtherEntity, out var projectile) || projectile.ProjectileSpent)
            args.Cancelled = true;
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _overlayManager.RemoveOverlay<ShipShieldOverlay>();
    }
}
