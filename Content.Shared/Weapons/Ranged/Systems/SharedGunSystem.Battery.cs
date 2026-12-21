using Content.Shared.Examine;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Prototypes; // Mono
using Robust.Shared.Serialization;

namespace Content.Shared.Weapons.Ranged.Systems;

public abstract partial class SharedGunSystem
{
    protected virtual void InitializeBattery()
    {
        // Trying to dump comp references hence the below
        // Hitscan
        SubscribeLocalEvent<HitscanBatteryAmmoProviderComponent, ComponentGetState>(OnBatteryGetState);
        SubscribeLocalEvent<HitscanBatteryAmmoProviderComponent, ComponentHandleState>(OnBatteryHandleState);
        SubscribeLocalEvent<HitscanBatteryAmmoProviderComponent, TakeAmmoEvent>(OnBatteryTakeAmmo);
        SubscribeLocalEvent<HitscanBatteryAmmoProviderComponent, CheckShootPrototypeEvent>(OnBatteryCheckProto); // Mono
        SubscribeLocalEvent<HitscanBatteryAmmoProviderComponent, GetAmmoCountEvent>(OnBatteryAmmoCount);
        SubscribeLocalEvent<HitscanBatteryAmmoProviderComponent, ExaminedEvent>(OnBatteryExamine);

        // Projectile
        SubscribeLocalEvent<ProjectileBatteryAmmoProviderComponent, ComponentGetState>(OnBatteryGetState);
        SubscribeLocalEvent<ProjectileBatteryAmmoProviderComponent, ComponentHandleState>(OnBatteryHandleState);
        SubscribeLocalEvent<ProjectileBatteryAmmoProviderComponent, TakeAmmoEvent>(OnBatteryTakeAmmo);
        SubscribeLocalEvent<ProjectileBatteryAmmoProviderComponent, CheckShootPrototypeEvent>(OnBatteryCheckProto); // Mono
        SubscribeLocalEvent<ProjectileBatteryAmmoProviderComponent, GetAmmoCountEvent>(OnBatteryAmmoCount);
        SubscribeLocalEvent<ProjectileBatteryAmmoProviderComponent, ExaminedEvent>(OnBatteryExamine);
    }

    private void OnBatteryHandleState(EntityUid uid, BatteryAmmoProviderComponent component, ref ComponentHandleState args)
    {
        if (args.Current is not BatteryAmmoProviderComponentState state)
            return;

        var refresh = component.Shots != state.Shots || component.Capacity != state.MaxShots; // Mono
        component.Shots = state.Shots;
        component.Capacity = state.MaxShots;
        component.FireCost = state.FireCost;

        if (component is HitscanBatteryAmmoProviderComponent hitscan && state.Prototype != null) // Shitmed Change
            hitscan.HitscanEntityProto = state.Prototype; // Mono - Changed to HitscanEntityProto
        // Mono
        else if (component is ProjectileBatteryAmmoProviderComponent projectile && state.Prototype != null)
            projectile.Prototype = state.Prototype;

        // Mono
        if (refresh)
            UpdateAmmoCount(uid, prediction: false);
    }

    private void OnBatteryGetState(EntityUid uid, BatteryAmmoProviderComponent component, ref ComponentGetState args)
    {
        var state = new BatteryAmmoProviderComponentState() // Shitmed Change
        {
            Shots = component.Shots,
            MaxShots = component.Capacity,
            FireCost = component.FireCost,
        };

        // Mono
        if (component is HitscanBatteryAmmoProviderComponent hitscan)
            state.Prototype = hitscan.HitscanEntityProto; // Mono - Changed to HitscanEntityProto
        else if (component is ProjectileBatteryAmmoProviderComponent { ModeChanged: true } projectile)
            state.Prototype = projectile.Prototype;

        args.State = state; // Shitmed Change
    }

    private void OnBatteryExamine(EntityUid uid, BatteryAmmoProviderComponent component, ExaminedEvent args)
    {
        args.PushMarkup(Loc.GetString("gun-battery-examine", ("color", AmmoExamineColor), ("count", component.Shots)));
    }

    // Mono
    public virtual void SetBatteryFireMode(Entity<ProjectileBatteryAmmoProviderComponent> gun, EntProtoId prototype, float cost)
    {
        gun.Comp.Prototype = prototype;
        gun.Comp.FireCost = cost;
        gun.Comp.ModeChanged = true;
        Dirty(gun);
    }

    // Mono
    private void OnBatteryTakeAmmo(EntityUid uid, BatteryAmmoProviderComponent component, TakeAmmoEvent args)
    {
        var shots = Math.Min(args.Shots, component.Shots);

        // Don't dirty if it's an empty fire.
        if (shots <= 0 || !TryTakeCharge(uid, component, shots))
            return;

        for (var i = 0; i < shots; i++)
            args.Ammo.Add(GetShootable(component, args.Coordinates));
    }

    // Mono
    private void OnBatteryCheckProto(EntityUid uid, BatteryAmmoProviderComponent comp, ref CheckShootPrototypeEvent args)
    {
        switch (comp)
        {
            case ProjectileBatteryAmmoProviderComponent proj:
                ProtoManager.TryIndex(proj.Prototype, out var proto);
                args.ShootPrototype = proto;
                break;
            case HitscanBatteryAmmoProviderComponent hitscan:
                ProtoManager.TryIndex(hitscan.HitscanEntityProto, out var hitProto);
                args.ShootPrototype = hitProto;
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private void OnBatteryAmmoCount(EntityUid uid, BatteryAmmoProviderComponent component, ref GetAmmoCountEvent args)
    {
        args.Count = component.Shots;
        args.Capacity = component.Capacity;
    }

    /// <summary>
    /// Mono - Update the battery (server-only) whenever fired.
    /// </summary>
    protected virtual bool TryTakeCharge(EntityUid uid, BatteryAmmoProviderComponent component, int shots)
    {
        component.Shots -= shots;
        UpdateAmmoCount(uid, prediction: false);
        UpdateBatteryAppearance(uid, component);
        Dirty(uid, component);
        return true;
    }

    protected void UpdateBatteryAppearance(EntityUid uid, BatteryAmmoProviderComponent component)
    {
        if (!TryComp<AppearanceComponent>(uid, out var appearance))
            return;

        Appearance.SetData(uid, AmmoVisuals.HasAmmo, component.Shots != 0, appearance);
        Appearance.SetData(uid, AmmoVisuals.AmmoCount, component.Shots, appearance);
        Appearance.SetData(uid, AmmoVisuals.AmmoMax, component.Capacity, appearance);
    }

    private (EntityUid? Entity, IShootable) GetShootable(BatteryAmmoProviderComponent component, EntityCoordinates coordinates)
    {
        switch (component)
        {
            case ProjectileBatteryAmmoProviderComponent proj:
                var ent = Spawn(proj.Prototype, coordinates);
                return (ent, EnsureShootable(ent));
            case HitscanBatteryAmmoProviderComponent hitscan:
                var hitscanEnt = Spawn(hitscan.HitscanEntityProto);
                return (hitscanEnt, EnsureShootable(hitscanEnt));
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    [Serializable, NetSerializable]
    private sealed class BatteryAmmoProviderComponentState : ComponentState
    {
        public int Shots;
        public int MaxShots;
        public float FireCost;
        public string? Prototype;
    }
}
