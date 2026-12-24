using Content.Server._Mono.FireControl;
using Content.Shared._Mono.Weapons.Ranged;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared.Projectiles;

namespace Content.Server._Mono.Weapons.Ranged.Systems;

public sealed class InfantryShotVisualsSystem : EntitySystem
{
    [Dependency] private InfantryGunVisualsSystem _guns = default!;

    public byte ResolveShot(EntityUid gun, out byte muzzleStyle)
    {
        muzzleStyle = 0;
        return HasComp<FireControllableComponent>(gun) ? (byte) 0 : _guns.ResolveShot(gun, out muzzleStyle);
    }

    public void ApplyShot(EntityUid uid, byte style, bool secondaryPellet = false)
    {
        if (style == 0 || !HasComp<InfantryRoundComponent>(uid) || !HasComp<ProjectileComponent>(uid))
            return;

        var visuals = EnsureComp<InfantryShotVisualsComponent>(uid);
        visuals.StyleAndSuppression = secondaryPellet ? (byte) (style | InfantryShotVisualProfilePrototype.SecondaryPellet) : style;
        Dirty(uid, visuals);
    }
}
