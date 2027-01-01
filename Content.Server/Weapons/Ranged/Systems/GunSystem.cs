using System.Linq;
using System.Numerics;
using Content.Server._Mono.Crocus; // Mono
using Content.Server._Mono.FireControl;
using Content.Server._Mono.Weapons.Ranged.Systems; // Mono
using Content.Server.Cargo.Systems;
using Content.Server.NPC.Components; // Mono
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
    [Dependency] private Content.Server._Mono.Expeditions.ExpeditionSquadSystem _expeditions = default!; // Mono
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
            : TryComp<NPCRangedCombatComponent>(user, out var ranged) && ranged.DeckGun == gunUid &&
              ranged.DeckShot is { } shot && shot.Aim == aim.Position && shot.Origin == fromMap.Position
                ? shot
                : _serverProjectiles.PlanZShot(user, fromMap, aim);
        // Mono End
        var mapDirection = toMap - fromMap.Position;
        var mapAngle = mapDirection.ToAngle();

        // If applicable, this ensures the projectile is parented to grid on spawn, instead of the map.
        // get gun's fromEnt-relative velocity
        // Mono Start
        var fromEnt = GetProjectileOrigin(gunUid, fromCoordinates, fromMap, out var gunVelocity);
        var predicted = !throwItems && user is { } shooter && HasComp<ActorComponent>(shooter) &&
                        !HasComp<FireControllableComponent>(gunUid) && CanPredictGun(shooter, (gunUid, gun));
        var random = predicted ? ShotRandom(gunUid) : default;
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
            var angle = GetRecoilAngle((gunUid, gun), mapDirection.ToAngle(), predicted, ref random); // Mono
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
            if (TryComp<CrocusDockworkerComponent>(firingUser, out var worker))
                EntityManager.System<CrocusOperationsSystem>().DockworkerShot((firingUser, worker), fromMap, mapDirection);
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
                // Mono Start
                var spread = GetPelletSpread(gunUid, ammoSpreadComp);
                for (var i = 0; i < ammoSpreadComp.Count; i++)
                {
                    var pellet = i == 0 ? ammoEnt : SpawnAttachedTo(ammoSpreadComp.Proto, fromEnt);
                    var angle = PelletAngle(mapAngle, spread, i, ammoSpreadComp.Count);
                    _shotVisuals.ApplyShot(pellet, visualStyle, secondaryPellet: i != ammoSpreadComp.Count / 2);
                    ShootOrThrow(pellet, angle.ToVec(), gunVelocity, gun, gunUid, user, offset, fromCoordinates, ammoEnt, zShot);
                    shotProjectiles.Add(pellet);
                }
                // Mono End
            }
            else
            {
                _shotVisuals.ApplyShot(ammoEnt, visualStyle); // Mono
                ShootOrThrow(ammoEnt, mapDirection, gunVelocity, gun, gunUid, user, offset, fromCoordinates, zShot: zShot, predicted: predicted); // Mono
                shotProjectiles.Add(ammoEnt);
            }
            MuzzleFlash(gunUid, muzzle, mapDirection.ToAngle(), user, muzzleStyle); // Mono
            // Mono Start
            var shotSound = sound ?? gun.SoundGunshotModified;
            PlayGunshot(gunUid, user, fromMap, shotSound, muzzleProfile, ammoSpreadComp != null);
            _expeditions.HearShot(user, fromMap, shotSound);
            // Mono End
        }
    }

    // Mono Start - add offset and fromCoordinates
    private void ShootOrThrow(EntityUid uid, Vector2 mapDirection, Vector2 gunVelocity, GunComponent gun, EntityUid gunUid, EntityUid? user,
                              float offset = 0f, EntityCoordinates? fromCoordinates = null, EntityUid? spreadSource = null,
                              SharedProjectileSystem.ZShot? zShot = null, bool predicted = false)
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
                zShot is { } plan ? Projectiles.GetZShotDestination(plan, mapDirection) : null,
                predicted);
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
