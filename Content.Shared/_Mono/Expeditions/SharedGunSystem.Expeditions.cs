using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Shared.Weapons.Ranged.Systems;

public abstract partial class SharedGunSystem
{
    public void FireExpeditionLane(EntityUid user, Entity<GunComponent> gun, EntityCoordinates point)
    {
        gun.Comp.Target = null;
        AttemptShoot(user, gun.Owner, gun.Comp, point);
    }

    public bool TryExpeditionAmmo(EntityUid gun, EntProtoId expected, out EntityUid source)
    {
        source = GetMagazineEntity(gun) ?? gun;
        if (source != gun)
            return MetaData(source).EntityPrototype?.ID == expected.Id;

        return TryComp<BallisticAmmoProviderComponent>(gun, out var drum) && drum.Proto == expected &&
               !drum.InfiniteUnspawned;
    }

    public bool CanTopOffExpeditionGun(EntityUid gun, EntProtoId expected, float threshold)
    {
        return TryExpeditionAmmo(gun, expected, out var magazine) &&
               TryComp<BallisticAmmoProviderComponent>(magazine, out var ammo) && ammo.Proto != null &&
               !ammo.InfiniteUnspawned && ammo.Count < ammo.Capacity && ammo.Count <= ammo.Capacity * threshold;
    }

    public bool TryReadyExpeditionGun(EntityUid user, EntityUid gun, EntityUid magazine, EntProtoId expected,
        bool reload, float topOff = 0)
    {
        if (_hands.GetActiveItem(user) != gun || !TryExpeditionAmmo(gun, expected, out var source) || source != magazine ||
            !TryComp<BallisticAmmoProviderComponent>(magazine, out var ammo) || ammo.Proto == null || ammo.InfiniteUnspawned)
            return false;

        var count = new GetAmmoCountEvent();
        RaiseLocalEvent(gun, ref count);
        if (reload != (count.Count == 0) && !(reload && topOff > 0 && CanTopOffExpeditionGun(gun, expected, topOff)))
            return false;

        if (reload)
            SetBallisticUnspawned((magazine, ammo), ammo.UnspawnedCount + ammo.Capacity - ammo.Count);

        if (TryComp<ChamberMagazineAmmoProviderComponent>(gun, out var chamber))
            SetBoltClosed(gun, chamber, true, user);
        else if (reload && TryComp<MagazineAmmoProviderComponent>(gun, out var provider))
        {
            UpdateMagazineAppearance(gun, provider, magazine);
            UpdateAmmoCount(gun);
        }

        return true;
    }
}
