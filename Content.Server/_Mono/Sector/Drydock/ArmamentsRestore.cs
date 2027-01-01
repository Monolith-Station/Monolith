using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private GunSystem _armGuns = default!;
    [Dependency] private SharedAppearanceSystem _armAppearance = default!;

    private bool TryApplyGun(EntityUid gun, LoadItem item, out string error)
    {
        error = ArmError;
        if (MetaData(gun).EntityPrototype is not { } proto || !IsArmGun(proto) || !ValidArmItem(item, proto) ||
            !TryRestoreArmItem(gun, item, Transform(gun).Coordinates) ||
            !TryCaptureGun(gun, out var restored, out _) || !SameContents(item, restored))
            return false;
        error = string.Empty;
        return true;
    }

    private static bool SameContents(LoadItem? expected, LoadItem? actual)
    {
        if (expected == null || actual == null)
            return expected == actual;
        if (expected.Proto != actual.Proto || expected.Count != actual.Count || expected.Spent != actual.Spent ||
            expected.VirtualCount != actual.VirtualCount || expected.VirtualProto != actual.VirtualProto ||
            expected.Infinite != actual.Infinite || expected.BoltClosed != actual.BoltClosed ||
            expected.Rounds.Count != actual.Rounds.Count || !SameContents(expected.Magazine, actual.Magazine) ||
            !SameContents(expected.Chamber, actual.Chamber))
            return false;
        for (var i = 0; i < expected.Rounds.Count; i++)
        {
            if (!SameContents(expected.Rounds[i], actual.Rounds[i]))
                return false;
        }
        return true;
    }

    private bool TrySpawnArmItem(LoadItem item, EntityCoordinates coords, out EntityUid uid)
    {
        uid = SpawnAttachedTo(item.Proto, coords);
        if (TryRestoreArmItem(uid, item, coords))
            return true;
        Del(uid);
        return false;
    }

    private bool TryRestoreArmItem(EntityUid uid, LoadItem item, EntityCoordinates coords)
    {
        if (TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) ||
            MetaData(uid).EntityPrototype?.ID != item.Proto)
            return false;

        if (TryComp<CartridgeAmmoComponent>(uid, out var cartridge) && cartridge.Spent != item.Spent)
        {
            cartridge.Spent = item.Spent;
            DirtyField(uid, cartridge, nameof(CartridgeAmmoComponent.Spent));
            if (HasComp<AppearanceComponent>(uid))
                _armAppearance.SetData(uid, AmmoVisuals.Spent, item.Spent);
        }

        if (cartridge != null)
            return true;

        if (_slots.GetItemOrNull(uid, ArmMagazine) is { } originalMagazine)
            Del(originalMagazine);
        if (_slots.GetItemOrNull(uid, ArmChamber) is { } originalChamber)
            Del(originalChamber);

        if (item.BoltClosed is { } closed)
        {
            if (!TryComp<ChamberMagazineAmmoProviderComponent>(uid, out var bolt))
                return false;
            _armGuns.SetBoltClosed(uid, bolt, closed);
            if (bolt.BoltClosed != closed)
                return false;
        }

        if (TryComp<BallisticAmmoProviderComponent>(uid, out var provider))
        {
            if (provider.InfiniteUnspawned != item.Infinite || provider.Proto?.Id != item.VirtualProto ||
                provider.Capacity < item.VirtualCount)
                return false;

            if (!_armGuns.TryResetDrydockAmmo((uid, provider), item.VirtualCount))
                return false;

            foreach (var run in item.Rounds)
            {
                if (run.Count > provider.Capacity - provider.Count ||
                    !_prototypes.TryIndex<EntityPrototype>(run.Proto, out var proto) || !ArmRoundFits(provider, proto))
                    return false;
                for (var i = 0; i < run.Count; i++)
                {
                    if (!TrySpawnArmItem(run, coords, out var round))
                        return false;
                    if (!provider.IgnoreWhitelist && _loadingWhitelist.IsWhitelistFailOrNull(provider.Whitelist, round) ||
                        !_armContainers.Insert(round, provider.Container))
                    {
                        Del(round);
                        return false;
                    }
                    _armGuns.AddBallisticAmmo((uid, provider), round);
                }
            }
            _armGuns.UpdateBallisticAppearance(uid, provider);
        }
        else if (item.Infinite || item.VirtualProto != null || item.Rounds.Count != 0)
            return false;

        return TryRestoreArmSlot(uid, ArmChamber, item.Chamber, coords) &&
               TryRestoreArmSlot(uid, ArmMagazine, item.Magazine, coords);
    }

    private bool TryRestoreArmSlot(EntityUid uid, string id, LoadItem? item, EntityCoordinates coords)
    {
        if (item == null)
            return _slots.GetItemOrNull(uid, id) == null;
        if (!_slots.TryGetSlot(uid, id, out var slot) || slot.ContainerSlot is not { } container ||
            slot.HasItem || !TrySpawnArmItem(item, coords, out var child))
            return false;
        if (_loadingWhitelist.CheckBoth(child, slot.Blacklist, slot.Whitelist) &&
            _armContainers.Insert(child, container) && slot.Item == child)
            return true;
        Del(child);
        return false;
    }
}
