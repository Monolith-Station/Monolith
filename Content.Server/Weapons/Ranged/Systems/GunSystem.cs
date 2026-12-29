using System.Linq;
using System.Numerics;
using Content.Server._Mono.FireControl;
using Content.Server._Mono.Weapons.Ranged.Systems; // Mono
using Content.Server.Cargo.Systems;
using Content.Server.Power.EntitySystems;
using Content.Server.Projectiles; // Mono
using Content.Server.Weapons.Ranged.Components;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared._Mono.Armor; // Mono
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Content.Shared.Effects; // Mono
using Robust.Server.GameObjects;
using Robust.Server.Player;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using Robust.Shared.Containers;
using Content.Shared.Interaction; // Frontier
using Content.Shared.Examine; // Frontier
using Content.Shared.Hands.Components;
using Content.Shared.Power;

namespace Content.Server.Weapons.Ranged.Systems;

public sealed partial class GunSystem : SharedGunSystem
{
    [Dependency] private DamageExamineSystem _damageExamine = default!;
    [Dependency] private PricingSystem _pricing = default!;
    [Dependency] private SharedColorFlashEffectSystem _color = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private StaminaSystem _stamina = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private RequireProjectileTargetSystem _requireProjectileTarget = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private ProjectileSystem _serverProjectiles = default!; // Mono
    private EntityQuery<AutoShootGunComponent> _autoShootGunQuery; // Mono
    private EntityQuery<DamageableComponent> _damageableQuery; // Mono

    [Dependency] private EntityQuery<ProjectileComponent> _projectileQuery = default!; // Mono
    [Dependency] private EntityQuery<HitscanBasicDamageComponent> _hitscanDamageQuery = default!; // Mono

    [Dependency] private InfantryShotVisualsSystem _shotVisuals = default!; // Mono

    private const float DamagePitchVariation = 0.05f;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<BallisticAmmoProviderComponent, PriceCalculationEvent>(OnBallisticPrice);
        SubscribeLocalEvent<AutoShootGunComponent, ActivateInWorldEvent>(OnActivateGun); // Frontier
        SubscribeLocalEvent<AutoShootGunComponent, ComponentInit>(OnGunInit); // Frontier
        SubscribeLocalEvent<AutoShootGunComponent, ComponentShutdown>(OnGunShutdown); // Frontier
        SubscribeLocalEvent<AutoShootGunComponent, ExaminedEvent>(OnGunExamine); // Frontier
        SubscribeLocalEvent<AutoShootGunComponent, PowerChangedEvent>(OnPowerChange); // Frontier
        SubscribeLocalEvent<AutoShootGunComponent, AnchorStateChangedEvent>(OnAnchorChange); // Frontier

        _autoShootGunQuery = GetEntityQuery<AutoShootGunComponent>(); // Mono
        _damageableQuery = GetEntityQuery<DamageableComponent>(); // Mono
    }

    private void OnBallisticPrice(EntityUid uid, BallisticAmmoProviderComponent component, ref PriceCalculationEvent args)
    {
        if (string.IsNullOrEmpty(component.Proto) || component.UnspawnedCount == 0 || component.InfiniteUnspawned) // Mono
            return;

        if (!ProtoManager.TryIndex<EntityPrototype>(component.Proto, out var proto))
        {
            Log.Error($"Unable to find fill prototype for price on {component.Proto} on {ToPrettyString(uid)}");
            return;
        }

        // Probably good enough for most.
        var price = _pricing.GetEstimatedPrice(proto);
        args.Price += price * component.UnspawnedCount;
    }

    public override void Shoot(EntityUid gunUid, GunComponent gun, List<(EntityUid? Entity, IShootable Shootable)> ammo,
        EntityCoordinates fromCoordinates, EntityCoordinates toCoordinates, out bool userImpulse, EntityUid? user = null, bool throwItems = false)
    {
        userImpulse = true;

        if (user != null)
        {
            var selfEvent = new SelfBeforeGunShotEvent(user.Value, (gunUid, gun), ammo);
            RaiseLocalEvent(user.Value, selfEvent);
            if (selfEvent.Cancelled)
            {
                userImpulse = false;
                return;
            }
        }

        var fromMap = TransformSystem.ToMapCoordinates(fromCoordinates);
        // Mono Start
        var aim = TransformSystem.ToMapCoordinates(toCoordinates);
        var toMap = aim.Position;
        var zShot = throwItems || gun.PhaseProjectiles || HasComp<FireControllableComponent>(gunUid)
            ? null
            : _serverProjectiles.PlanZShot(user, fromMap, aim);
        // Mono End
        var mapDirection = toMap - fromMap.Position;
        var mapAngle = mapDirection.ToAngle();

        // If applicable, this ensures the projectile is parented to grid on spawn, instead of the map.
        var fromEnt = Maps.TryFindGridAt(fromMap, out var gridUid, out var grid)
            ? _transform.WithEntityId(fromCoordinates, gridUid)
            : _transform.ToCoordinates(fromMap);

        // get gun's fromEnt-relative velocity
        // Mono Start
        var gunVelocity = Physics.GetMapLinearVelocity(gunUid);
        if (grid != null && _physQuery.TryComp(gridUid, out var gridBody))
            gunVelocity -= Physics.GetLinearVelocity(gridUid, fromEnt.Position, gridBody);
        // Mono End

        // I must be high because this was getting tripped even when true.
        // DebugTools.Assert(direction != Vector2.Zero);
        var shotProjectiles = new List<EntityUid>(ammo.Count);
        // Mono Start
        byte muzzleProfile = 0;
        var visualStyle = throwItems ? (byte) 0 : _shotVisuals.ResolveShot(gunUid, out muzzleProfile);
        // Mono End

        var offset = -1f; // Mono
        foreach (var (ent, shootable) in ammo)
        {
            offset = offset == -1f ? 0f : offset + 1f / ammo.Count;
            // Mono - move into foreach
            var angle = GetRecoilAngle(Timing.CurTime, gun, mapDirection.ToAngle());
            // Update shot based on the recoil
            toMap = fromMap.Position + angle.ToVec() * mapDirection.Length();
            mapDirection = toMap - fromMap.Position;

            // pneumatic cannon doesn't shoot bullets it just throws them, ignore ammo handling
            if (throwItems && ent != null)
            {
                ShootOrThrow(ent.Value, mapDirection, gunVelocity, gun, gunUid, user, offset);
                continue;
            }

            switch (shootable)
            {
                // Cartridge shoots something else
                case CartridgeAmmoComponent cartridge:
                    if (!cartridge.Spent)
                    {
                        var uid = Spawn(cartridge.Prototype, fromEnt);
                        // Mono - check for muzzle flash of gun
                        var muzzleFlash = cartridge.MuzzleFlash;
                        if (gun.MuzzleFlash != null)
                            muzzleFlash = gun.MuzzleFlash;
                        CreateAndFireProjectiles(uid, offset, muzzleFlash, cartridge.SoundGunshot);

                        RaiseLocalEvent(ent!.Value, new AmmoShotEvent()
                        {
                            FiredProjectiles = shotProjectiles,
                        });

                        SetCartridgeSpent(ent.Value, cartridge, true);

                        if (cartridge.DeleteOnSpawn)
                            Del(ent.Value);
                    }
                    else
                    {
                        userImpulse = false;
                        Audio.PlayPredicted(gun.SoundEmpty, gunUid, user);
                    }

                    // Something like ballistic might want to leave it in the container still
                    if (!cartridge.DeleteOnSpawn && !Containers.IsEntityInContainer(ent!.Value))
                        EjectCartridge(ent.Value, angle, false); //Mono: false: prevents shotguns from overlapping ejection sound

                    Dirty(ent!.Value, cartridge);
                    break;
                // Ammo shoots itself
                case AmmoComponent newAmmo:
                    if (ent == null)
                        break;
                    // Mono - check for muzzle flash of gun
                    var newMuzzleFlash = newAmmo.MuzzleFlash;
                    if (gun.MuzzleFlash != null)
                        newMuzzleFlash = gun.MuzzleFlash;
                    CreateAndFireProjectiles(ent.Value, offset, newMuzzleFlash);

                    break;

                case HitscanAmmoComponent hitscanammo:
                    if (ent == null)
                        break;
                    CreateAndFireProjectiles(ent.Value, offset);

                    Del(ent);
                    break;

                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        // Mono Start
        if (user is { } firingUser && shotProjectiles.Count > 0)
        {
            var fired = new ArmorGunFiredEvent();
            RaiseLocalEvent(firingUser, ref fired);
        }
        // Mono End

        RaiseLocalEvent(gunUid, new AmmoShotEvent()
        {
            FiredProjectiles = shotProjectiles,
        });

        void CreateAndFireProjectiles(EntityUid ammoEnt, float offset = 0f, EntProtoId? muzzle = null, SoundSpecifier? sound = null)
        {
            var muzzleStyle = muzzleProfile != 0 && HasComp<InfantryRoundComponent>(ammoEnt) ? muzzleProfile : (byte) 0; // Mono
            if (TryComp<ProjectileSpreadComponent>(ammoEnt, out var ammoSpreadComp))
            {
                var spreadEvent = new GunGetAmmoSpreadEvent(ammoSpreadComp.Spread);
                RaiseLocalEvent(gunUid, ref spreadEvent);

                var angles = LinearSpread(mapAngle - spreadEvent.Spread / 2,
                    mapAngle + spreadEvent.Spread / 2, ammoSpreadComp.Count);

                _shotVisuals.ApplyShot(ammoEnt, visualStyle, secondaryPellet: true); // Mono
                ShootOrThrow(ammoEnt, angles[0].ToVec(), gunVelocity, gun, gunUid, user, offset, fromCoordinates, ammoEnt, zShot); // Mono
                shotProjectiles.Add(ammoEnt);

                for (var i = 1; i < ammoSpreadComp.Count; i++)
                {
                    var newuid = Spawn(ammoSpreadComp.Proto, fromEnt);
                    _shotVisuals.ApplyShot(newuid, visualStyle, secondaryPellet: i != ammoSpreadComp.Count / 2); // Mono
                    ShootOrThrow(newuid, angles[i].ToVec(), gunVelocity, gun, gunUid, user, offset, fromCoordinates, ammoEnt, zShot); // Mono
                    shotProjectiles.Add(newuid);
                }
            }
            else
            {
                _shotVisuals.ApplyShot(ammoEnt, visualStyle); // Mono
                ShootOrThrow(ammoEnt, mapDirection, gunVelocity, gun, gunUid, user, offset, fromCoordinates, zShot: zShot); // Mono
                shotProjectiles.Add(ammoEnt);
            }
            MuzzleFlash(gunUid, muzzle, mapDirection.ToAngle(), user, muzzleStyle); // Mono
            PlayGunshot(gunUid, user, fromMap, sound ?? gun.SoundGunshotModified, muzzleProfile, ammoSpreadComp != null); // Mono
        }
    }

    // Mono Start - add offset and fromCoordinates
    private void ShootOrThrow(EntityUid uid, Vector2 mapDirection, Vector2 gunVelocity, GunComponent gun, EntityUid gunUid, EntityUid? user,
                              float offset = 0f, EntityCoordinates? fromCoordinates = null, EntityUid? spreadSource = null,
                              ProjectileSystem.ZShot? zShot = null)
    // Mono End
    {
        if (gun.Target is { } target && !TerminatingOrDeleted(target))
        {
            var targeted = EnsureComp<TargetedProjectileComponent>(uid);
            targeted.Target = target;
            Dirty(uid, targeted);
        }

        // mono
        var damageModifier = new GunDamageModifierEvent(gun.DamageModifier);
        RaiseLocalEvent(gunUid, ref damageModifier);

        if (HasComp<HitscanAmmoComponent>(uid))
        {
            if (_hitscanDamageQuery.TryComp(uid, out var hitscanDamageComp))
                hitscanDamageComp.Damage *= damageModifier.Modifier;

            ShootHitscan(
                uid,
                fromCoordinates,
                mapDirection,
                gunUid,
                user,
                // Mono Start
                gun.Target,
                zShot is { } plan ? _serverProjectiles.GetHitscanDestination(plan, mapDirection) : null);
                // Mono End

            return;
        }

        // Do a throw
        if (!_projectileQuery.TryComp(uid, out var projectileComp))
        {
            RemoveShootable(uid);
            // TODO: Someone can probably yeet this a billion miles so need to pre-validate input somewhere up the call stack.
            ThrowingSystem.TryThrow(uid, mapDirection, gun.ProjectileSpeedModified, user);
            return;
        }

        // Mono - Infantry prediction is visual only. Keep server collisions for all guns.
        projectileComp.SpreadSource = spreadSource;
        projectileComp.Damage *= damageModifier.Modifier;

        ShootProjectile(uid,
            mapDirection,
            gunVelocity,
            gunUid,
            user,
            gun.ProjectileSpeedModified,
            offset); // Mono - add offset

        // Mono Start
        if (zShot is { } shot)
            _serverProjectiles.ArmZShot((uid, projectileComp), shot);

        if (gun.PhaseProjectiles && HasComp<FireControllableComponent>(gunUid))
            EnsureComp<ProjectileGridPhaseComponent>(uid);
        // Mono End
    }

    /// <summary>
    /// Gets a linear spread of angles between start and end.
    /// </summary>
    /// <param name="start">Start angle in degrees</param>
    /// <param name="end">End angle in degrees</param>
    /// <param name="intervals">How many shots there are</param>
    private Angle[] LinearSpread(Angle start, Angle end, int intervals)
    {
        var angles = new Angle[intervals];
        DebugTools.Assert(intervals > 1);

        for (var i = 0; i <= intervals - 1; i++)
        {
            angles[i] = new Angle(start + (end - start) * i / (intervals - 1));
        }

        return angles;
    }

    private Angle GetRecoilAngle(TimeSpan curTime, GunComponent component, Angle direction)
    {
        var timeSinceLastFire = (curTime - component.LastFire).TotalSeconds;
        var newTheta = MathHelper.Clamp(component.CurrentAngle.Theta + component.AngleIncreaseModified.Theta - component.AngleDecayModified.Theta * timeSinceLastFire, component.MinAngleModified.Theta, component.MaxAngleModified.Theta);
        component.CurrentAngle = new Angle(newTheta);
        component.LastFire = component.NextFire;

        // Convert it so angle can go either side.
        var random = Random.NextFloat(-0.5f, 0.5f);
        var spread = component.CurrentAngle.Theta * random;
        var angle = new Angle(direction.Theta + component.CurrentAngle.Theta * random);
        DebugTools.Assert(spread <= component.MaxAngleModified.Theta);
        return angle;
    }

    protected override void Popup(string message, EntityUid? uid, EntityUid? user) { }

    protected override void CreateEffect(EntityUid gunUid, MuzzleFlashEvent message, EntityUid? user = null)
    {
        var filter = Robust.Shared.Player.Filter.Pvs(gunUid, 0.6f, EntityManager); // Mono - default -> 0.6f

        if (TryComp<ActorComponent>(user, out var actor))
            filter.RemovePlayer(actor.PlayerSession);

        RaiseNetworkEvent(message, filter);
    }

    public override void PlayImpactSound(EntityUid otherEntity, DamageSpecifier? modifiedDamage, SoundSpecifier? weaponSound, bool forceWeaponSound, Robust.Shared.Player.Filter? filter = null, Entity<ProjectileComponent, PhysicsComponent>? projectile = null)
    {
        DebugTools.Assert(!Deleted(otherEntity), "Impact sound entity was deleted");

        filter ??= Filter.Pvs(otherEntity, entityManager: EntityManager);

        // Like projectiles and melee,
        // 1. Entity specific sound
        // 2. Ammo's sound
        // 3. Nothing
        var playedSound = false;

        if (!forceWeaponSound && modifiedDamage != null && modifiedDamage.GetTotal() > 0 && TryComp<RangedDamageSoundComponent>(otherEntity, out var rangedSound))
        {
            var type = SharedMeleeWeaponSystem.GetHighestDamageSound(modifiedDamage, ProtoManager);

            if (type != null && rangedSound.SoundTypes?.TryGetValue(type, out var damageSoundType) == true)
            {
                Audio.PlayPvs(damageSoundType, otherEntity, AudioParams.Default.WithVariation(DamagePitchVariation));
                playedSound = true;
            }
            else if (type != null && rangedSound.SoundGroups?.TryGetValue(type, out var damageSoundGroup) == true)
            {
                Audio.PlayPvs(damageSoundGroup, otherEntity, AudioParams.Default.WithVariation(DamagePitchVariation));
                playedSound = true;
            }
        }

        if (!playedSound && weaponSound != null)
        {
            Audio.PlayPvs(weaponSound, otherEntity);
        }
    }
}
