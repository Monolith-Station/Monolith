using Content.Shared.Damage;
using Content.Shared.Damage.Events;
using Content.Shared.Power;
using Content.Shared.Power.Components;
using Content.Shared.PowerCell.Components;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Prototypes;
using Content.Server.Power.EntitySystems;
using Content.Server.PowerCell; // Mono

namespace Content.Server.Weapons.Ranged.Systems;

public sealed partial class GunSystem
{
    [Dependency] private BatterySystem _battery = default!; // Mono
    [Dependency] private PowerCellSystem _powerCell = default!; // Mono
    protected override void InitializeBattery()
    {
        base.InitializeBattery();

        // Hitscan
        SubscribeLocalEvent<HitscanBatteryAmmoProviderComponent, ComponentStartup>(OnBatteryStartup);
        SubscribeLocalEvent<HitscanBatteryAmmoProviderComponent, ChargeChangedEvent>(OnBatteryChargeChange);
        SubscribeLocalEvent<HitscanBatteryAmmoProviderComponent, DamageExamineEvent>(OnBatteryDamageExamine);
        SubscribeLocalEvent<HitscanBatteryAmmoProviderComponent, PowerCellChangedEvent>(OnPowerCellChanged);

        // Projectile
        SubscribeLocalEvent<ProjectileBatteryAmmoProviderComponent, ComponentStartup>(OnBatteryStartup);
        SubscribeLocalEvent<ProjectileBatteryAmmoProviderComponent, ChargeChangedEvent>(OnBatteryChargeChange);
        SubscribeLocalEvent<ProjectileBatteryAmmoProviderComponent, DamageExamineEvent>(OnBatteryDamageExamine);
        SubscribeLocalEvent<ProjectileBatteryAmmoProviderComponent, PowerCellChangedEvent>(OnPowerCellChanged);
    }

    private void OnBatteryStartup(EntityUid uid, BatteryAmmoProviderComponent component, ComponentStartup args)
    {
        UpdateShots(uid, component);
    }

    private void OnBatteryChargeChange(EntityUid uid, BatteryAmmoProviderComponent component, ref ChargeChangedEvent args)
    {
        UpdateShots(uid, component, args.Charge, args.MaxCharge);
    }
    // Mono Start - Call UpdateShots when a power cell is added/removed/changed
    private void OnPowerCellChanged(EntityUid uid, BatteryAmmoProviderComponent component, PowerCellChangedEvent args)
    {
        UpdateShots(uid, component);
    }
    // Mono End

    // Mono
    public override void SetBatteryFireMode(Entity<ProjectileBatteryAmmoProviderComponent> gun, EntProtoId prototype, float cost)
    {
        base.SetBatteryFireMode(gun, prototype, cost);
        UpdateShots(gun, gun.Comp);
    }

    // Mono Start - Call UpdateShots on internal battery if available, if not call using a power cell
    private void UpdateShots(EntityUid uid, BatteryAmmoProviderComponent component)
    {
        if (TryComp<BatteryComponent>(uid, out var battery))
        {
            UpdateShots(uid, component, battery.CurrentCharge, battery.MaxCharge);
            return;
        }

        if (_powerCell.TryGetBatteryFromSlot(uid, out var cellBattery))
        {
            UpdateShots(uid, component, cellBattery.CurrentCharge, cellBattery.MaxCharge);
        }
        else
        {
            UpdateShots(uid, component, 0, component.Capacity * component.FireCost);
        }
    }
    // Mono End

    private void UpdateShots(EntityUid uid, BatteryAmmoProviderComponent component, float charge, float maxCharge)
    {
        var shots = (int)(charge / component.FireCost);
        var maxShots = (int)(maxCharge / component.FireCost);

        if (component.Shots != shots || component.Capacity != maxShots)
        {
            Dirty(uid, component);
        }

        component.Shots = shots;
        component.Capacity = maxShots;
        UpdateBatteryAppearance(uid, component);
    }

    // Mono - modified for handling AP
    private void OnBatteryDamageExamine(EntityUid uid, BatteryAmmoProviderComponent component, ref DamageExamineEvent args)
    {
        var damageT = GetDamage(component);

        if (damageT == null)
            return;

        var damageSpec = damageT.Value.Item1;
        var ap = damageT.Value.Item2;

        var damageType = component switch
        {
            HitscanBatteryAmmoProviderComponent => Loc.GetString("damage-hitscan"),
            ProjectileBatteryAmmoProviderComponent => Loc.GetString("damage-projectile"),
            _ => throw new ArgumentOutOfRangeException(),
        };

        _damageExamine.AddDamageExamine(args.Message, Damageable.ApplyUniversalAllModifiers(damageSpec), damageType, ap);
    }

    // Mono - modified for handling AP
    private (DamageSpecifier, float)? GetDamage(BatteryAmmoProviderComponent component)
    {
        if (component is ProjectileBatteryAmmoProviderComponent battery)
        {
            if (ProtoManager.Index<EntityPrototype>(battery.Prototype).Components
                .TryGetValue(Factory.GetComponentName<ProjectileComponent>(), out var projectile))
            {
                var p = (ProjectileComponent)projectile.Component;

                if (!p.Damage.Empty)
                {
                    return (p.Damage * Damageable.UniversalProjectileDamageModifier, p.ArmorPenetration);
                }
            }

            return null;
        }

        if (component is HitscanBatteryAmmoProviderComponent hitscan)
        {
            var dmg = ProtoManager.Index(hitscan.HitscanEntityProto);
            if (!dmg.TryGetComponent<HitscanBasicDamageComponent>(out var basicDamageComp, Factory))
                return null;

            return (basicDamageComp.Damage * Damageable.UniversalHitscanDamageModifier, basicDamageComp.ArmorPenetration);
        }

        return null;
    }

    // Mono Start - Reduce charge in internal battery, reduce in power cell if not available
    protected override bool TryTakeCharge(EntityUid uid, BatteryAmmoProviderComponent component, int shots)
    {
        var cost = component.FireCost * shots;
        var paid = TryComp<BatteryComponent>(uid, out var battery)
            ? _battery.TryUseCharge(uid, cost, battery)
            : TryComp<PowerCellSlotComponent>(uid, out var slot) && _powerCell.TryUseCharge(uid, cost, slot);
        if (!paid)
            UpdateShots(uid, component);
        return paid;
    }
    // Mono End
}
