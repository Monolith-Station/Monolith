using Content.Shared._Mono.Sector.Drydock;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private bool TryPlanArmaments(LoadPlan plan, ResolvedLoad load, out string error)
    {
        error = ArmError;
        var target = load.Target;
        var request = load.Request;
        if (!target.Editable || request.TargetId != target.Id || request.Quantity < 1 || load.UnitsPerPack < 1 ||
            target.Kind != "Gun" ||
            !_prototypes.TryIndex<EntityPrototype>(load.Product, out var product) || product.Abstract)
            return false;

        var index = -1;
        var arms = plan.Hull.Arms;
        for (var i = 0; i < arms.Count; i++)
        {
            var key = arms[i].Key;
            if (key.Kind != "gun" || target.X != key.X || target.Y != key.Y)
                continue;
            if (index >= 0)
                return false;
            index = i;
        }
        if (index < 0 || !arms[index].Present || arms[index].Item is not { } gun || target.Host != gun.Proto ||
            !_prototypes.TryIndex<EntityPrototype>(gun.Proto, out var host) || !ValidArmItem(gun, host))
            return false;

        var units = request.Quantity;
        var stockIndex = -1;
        LoadItem ammo;
        switch (request.Source)
        {
            case LoadSource.Stock:
                if (units != 1 || string.IsNullOrEmpty(request.StockId) || load.StockItem is not { } selected ||
                    selected.Proto != load.Product)
                    return false;
                stockIndex = plan.Rack.Ammo.FindIndex(entry => ReferenceEquals(entry, selected));
                if (stockIndex < 0)
                    return false;
                ammo = selected;
                break;
            case LoadSource.Purchase:
                if (request.StockId != null || load.StockItem != null)
                    return false;
                product.TryComp<BallisticAmmoProviderComponent>(out var magazine, Factory);
                if (host.ID is "WeaponTurretDravon" or "WeaponTurretDravonFlak")
                {
                    if (product.ID is not ("90mmMagazineHE" or "90mmMagazineAP" or "90mmMagazineFlak") ||
                        magazine?.InfiniteUnspawned != true)
                        return false;
                }
                else if (magazine?.InfiniteUnspawned == true)
                    return false;
                if (host.ID == "WeaponTurretSandbox" && product.ID != "SandboxHEMissile")
                    return false;
                ammo = new LoadItem
                {
                    Proto = product.ID,
                    Count = 1,
                    VirtualProto = magazine?.Proto?.Id,
                    VirtualCount = magazine is { InfiniteUnspawned: false, Proto: not null } ? magazine.Capacity : 0,
                    Infinite = magazine?.InfiniteUnspawned == true,
                    Rounds = new(),
                };
                break;
            default:
                return false;
        }

        if (!CanLoadAmmo(gun.Proto, ammo))
            return false;
        var dravon = gun.Proto is "WeaponTurretDravon" or "WeaponTurretDravonFlak";
        if (dravon && (!ammo.Infinite || ammo.Proto is not ("90mmMagazineHE" or "90mmMagazineAP" or "90mmMagazineFlak")))
            return false;
        LoadItem result;
        if (product.HasComp<BallisticAmmoProviderComponent>(Factory))
        {
            if (units != 1 || gun.Magazine != null && (!dravon || stockIndex < 0 || gun.Magazine.Proto == ammo.Proto ||
                    !gun.Magazine.Infinite || gun.Magazine.Proto is not ("90mmMagazineHE" or "90mmMagazineAP" or "90mmMagazineFlak")))
                return false;
            result = gun with { Magazine = ammo };
        }
        else
        {
            if (!host.TryComp<BallisticAmmoProviderComponent>(out var provider, Factory))
                return false;
            var remaining = provider.Capacity - (gun.Infinite ? 0 : gun.VirtualCount);
            foreach (var round in gun.Rounds)
                remaining -= round.Count;
            if (units > remaining)
                return false;
            var rounds = new List<LoadItem>(gun.Rounds);
            AppendArmRound(rounds, ammo with { Count = units });
            result = gun with { Rounds = rounds };
        }

        if (!ValidArmItem(result, host))
            return false;
        if (stockIndex >= 0)
        {
            if (gun.Magazine != null)
                plan.Rack.Ammo[stockIndex] = gun.Magazine;
            else
                plan.Rack.Ammo.RemoveAt(stockIndex);
        }
        arms[index] = arms[index] with { Item = result };
        error = string.Empty;
        return true;
    }
}
