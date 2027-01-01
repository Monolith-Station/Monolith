using Content.Shared._Crescent.Hardpoints;
using Content.Shared.Construction.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.Drydock;

[DataDefinition, Serializable, NetSerializable]
public partial struct StoredHardpoint
{
    [DataField]
    public int X { get; set; }

    [DataField]
    public int Y { get; set; }

    [DataField]
    public string Mount { get; set; }

    [DataField]
    public string? Gun { get; set; }

    public static bool CanStore(EntityPrototype gun, IComponentFactory factory)
    {
        return !gun.Abstract && gun.HasComp<HardpointAnchorableOnlyComponent>(factory) &&
               gun.HasComp<GunComponent>(factory) && gun.HasComp<AnchorableComponent>(factory);
    }

    public static bool Fits(HardpointComponent mount, EntityPrototype gun, IComponentFactory factory)
    {
        return CanStore(gun, factory) && gun.TryComp<HardpointAnchorableOnlyComponent>(out var weapon, factory) &&
               SharedHardpointSystem.TypesCompatible(mount.CompatibleTypes, weapon.CompatibleTypes) &&
               SharedHardpointSystem.SizeCompatible(mount.CompatibleSizes, weapon.CompatibleSizes);
    }
}
