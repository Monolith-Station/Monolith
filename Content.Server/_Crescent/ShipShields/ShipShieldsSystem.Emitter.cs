using Content.Server._Crescent.ShipShields.Components;
using Content.Shared._Crescent.ShipShields;
using Content.Server.Power.Components;
using Content.Shared.Projectiles;
using Content.Shared.Coordinates; // Mono
using Robust.Shared.Physics.Components;
using Content.Server.Emp;
using Content.Server.Explosion.EntitySystems;
using Content.Server.Station.Systems;
using Content.Server._Mono.Ships;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Content.Shared.Examine;
using Content.Server.Explosion.Components;
using Content.Shared._CE.Camera;
using Content.Shared.Explosion;
using Content.Shared.Explosion.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Crescent.ShipShields;

public partial class ShipShieldsSystem
{
    private const float MAX_EMP_DAMAGE = 10000f;
    [Dependency] private TriggerSystem _trigger = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private ShipShieldProjectorSystem _projectors = default!;
    private static readonly SoundSpecifier ProjectorCrashSound = new SoundPathSpecifier("/Audio/_CE/Explosions/shieldfail.ogg");
    public void InitializeEmitters()
    {
        SubscribeLocalEvent<ShipShieldEmitterComponent, ShieldDeflectedEvent>(OnShieldDeflected);
        SubscribeLocalEvent<ShipShieldEmitterComponent, ShieldDeflectedHitscanEvent>(OnShieldDeflectedHitscan); // Mono - for hitscans
        SubscribeLocalEvent<ShipShieldEmitterComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<ShipShieldEmitterComponent, ComponentRemove>(OnRemoved);
    }


    private void OnRemoved(Entity<ShipShieldEmitterComponent> owner, ref ComponentRemove remove)
    {
        var parent = Transform(owner.Owner).GridUid;
        if (parent is null)
            return;
        UnshieldEntity(parent.Value, null);
    }

    private void OnShieldDeflectedHitscan(EntityUid uid, ShipShieldEmitterComponent component, ShieldDeflectedHitscanEvent args)
    { // Mono - for hitscan damage
        var damage = args.Damage.GetTotal().Float(); // Mono
        component.Damage += damage;
        // Mono
        ExplosiveComponent? explosion = null;
        if (args.SpawnedEntity is { } spawned && _prototypeManager.TryIndex(spawned, out var proto) &&
            proto.TryComp<ExplosiveComponent>(out explosion, Factory) && _prototypeManager.TryIndex(explosion.ExplosionType, out var type))
            component.Damage += explosion.TotalIntensity * (float) type.DamagePerIntensity.GetTotal();

        _impactEffects.ShieldHit(component, damage, args.Origin, args.Offset, explosion);
    }

    private void OnShieldDeflected(EntityUid uid, ShipShieldEmitterComponent component, ShieldDeflectedEvent args)
    {
        var direct = args.Projectile.Damage.GetTotal().Float(); // Mono
        var damage = direct; // Mono
        if (TryComp<EmpOnTriggerComponent>(args.Deflected, out var emp))
        {
            var empDamage = Math.Clamp(emp.EnergyConsumption, 0f, MAX_EMP_DAMAGE); // Mono
            component.Damage += empDamage; // Mono
            damage += empDamage; // Mono
            _trigger.Trigger(args.Deflected);
        }

        if (TryComp<ExplosiveComponent>(args.Deflected, out var exp) && _prototypeManager.TryIndex(exp.ExplosionType, out var type))
        {
            component.Damage += exp.TotalIntensity * (float)type.DamagePerIntensity.GetTotal();
        }

        component.Damage += direct; // Mono
        _impactEffects.ShieldHit(component, damage, args.Deflected.ToCoordinates(), explosion: exp); // Mono
        args.Projectile.ProjectileSpent = true;

        QueueDel(args.Deflected);
    }

    public bool TryAbsorbCrash(EntityUid grid, float totalIntensity)
    {
        var damage = totalIntensity;
        if (_prototypeManager.TryIndex<ExplosionPrototype>(ExplosionSystem.DefaultExplosionPrototypeId, out var explosion))
            damage *= (float) explosion.DamagePerIntensity.GetTotal();

        if (_projectors.TryAbsorbCrash(grid, damage, out var overloaded))
        {
            if (overloaded)
                PlayCrashOverload(grid, totalIntensity, ProjectorCrashSound);
            return true;
        }

        if (!TryComp<ShipShieldedComponent>(grid, out var shielded) ||
            shielded.Source is not { } source ||
            !TryComp<ShipShieldEmitterComponent>(source, out var emitter) ||
            emitter.Shield is null)
            return false;

        emitter.Damage += damage;
        AdjustEmitterLoad(source, emitter);
        if (emitter.Damage <= emitter.DamageLimit)
            return true;

        emitter.OverloadAccumulator = MathF.Max(emitter.OverloadAccumulator, emitter.CrashRespoolTime);
        emitter.CrashRespooling = true;

        PlayCrashOverload(grid, totalIntensity, emitter.CrashShutdownSound);
        UnshieldEntity(grid);
        emitter.Shield = null;
        emitter.Shielded = null;
        return true;
    }

    private void PlayCrashOverload(EntityUid grid, float totalIntensity, SoundSpecifier sound)
    {
        var filter = Filter.BroadcastGrid(grid);
        _audio.PlayGlobal(sound, filter, true, sound.Params);
        RaiseNetworkEvent(new RadialShakeEvent
        {
            Duration = 1.5f,
            Amplitude = Math.Clamp(totalIntensity / 1500f, 0.6f, 1.2f),
        }, filter);
    }

    private void OnExamined(EntityUid uid, ShipShieldEmitterComponent component, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        args.PushMarkup(Loc.GetString("shield-emitter-examine", ("basedraw", component.BaseDraw), ("additional", CalculateLoadDamage(component))));
        if (component.CrashRespooling && component.OverloadAccumulator > 0f)
            args.PushMarkup(Loc.GetString("shield-emitter-examine-crash-respool", ("seconds", MathF.Ceiling(component.OverloadAccumulator))));
        if (HasComp<ShipShieldDisabledGridComponent>(Transform(uid).GridUid))
            args.PushMarkup(Loc.GetString("shield-emitter-examine-invalid-grid"));
    }

    internal static float CalculateLoadDamage(ShipShieldEmitterComponent emitter) // Mono
    {
        return (float)Math.Clamp(Math.Pow(emitter.Damage, emitter.DamageExp) * emitter.PowerModifier, 0f, emitter.MaxDraw);
    }

    private void AdjustEmitterLoad(EntityUid uid, ShipShieldEmitterComponent? emitter = null, ApcPowerReceiverComponent? receiver = null)
    {
        if (!Resolve(uid, ref emitter, ref receiver))
            return;

        receiver.Load = emitter.BaseDraw + CalculateLoadDamage(emitter);
    }
}
