using System.Linq;
using System.Numerics;
using Content.Server.Explosion.EntitySystems;
using Content.Shared._Mono.Grid;
using Content.Shared._Mono.SpaceArtillery;
using Content.Shared.Damage;
using Content.Shared.Light.Components;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Grid;

public sealed partial class GridImpactEffectsSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private const string ImpactSound = "ShuttleImpactSound";
    private const string CreakSound = "MonoCreakingAmbience";
    private const float CooldownSeconds = 7f;
    private const float MinProjectileDamage = 8000f;
    private const float MinExplosionIntensity = 2000f;
    private const float RecoverySeconds = 35f;
    private const float DamageForFullStress = 30000f;
    private const int MaxSpallPerWindow = 4;
    private const float SpallWindowSeconds = 0.5f;

    private TimeSpan _nextImpact;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<HitscanRadarSignatureComponent, HitscanDamageDealtEvent>(OnHitscanDamage);
    }

    private void OnHitscanDamage(Entity<HitscanRadarSignatureComponent> ent, ref HitscanDamageDealtEvent args)
    {
        if (!TryComp(args.Target, out TransformComponent? target) || !target.Anchored ||
            target.GridUid is not { } grid || TerminatingOrDeleted(grid))
            return;

        var damage = args.DamageDealt.GetTotal().Float();
        if (damage > 0f)
        {
            var stress = AddStress(grid, _transform.GetMapCoordinates(target), damage / DamageForFullStress);
            RecordHullHit(grid, stress, damage, null);
        }
    }

    public void Projectile(EntityUid grid, EntityUid projectile, MapCoordinates? position, DamageSpecifier damageSpec,
        Vector2 velocity, bool penetrated)
    {
        if (TerminatingOrDeleted(grid))
            return;

        var damage = damageSpec.DamageDict;
        damage.TryGetValue("Structural", out var structural);
        damage.TryGetValue("Blunt", out var blunt);
        damage.TryGetValue("Piercing", out var piercing);
        var total = (structural + blunt + piercing).Float();
        if (total < MinProjectileDamage && !HasComp<ShipWeaponProjectileComponent>(projectile))
            return;

        var point = position ?? _transform.GetMapCoordinates(projectile);
        damage.TryGetValue("Heat", out var heat);
        var hullDamage = total + heat.Float();
        if (hullDamage <= 0f)
            return;

        var stress = AddStress(grid, point, hullDamage / DamageForFullStress);
        float? direction = penetrated && velocity.LengthSquared() > 0.01f
            ? MathF.Atan2(velocity.Y, velocity.X) - (float) _transform.GetWorldRotation(grid).Theta
            : null;
        RecordHullHit(grid, stress, hullDamage, direction);
        if (direction is { } angle && total >= 250f)
        {
            if (_timing.CurTime >= stress.SpallWindow)
            {
                stress.SpallWindow = _timing.CurTime + TimeSpan.FromSeconds(SpallWindowSeconds);
                stress.SpallCount = 0;
            }

            if (stress.SpallCount < MaxSpallPerWindow)
            {
                stress.SpallCount++;
                var strength = MathF.Min(1f, MathF.Sqrt(total / MinProjectileDamage));
                SendLocalEffect(grid, point, GridImpactKind.Spall, strength, stress.LastImpact, angle);
            }
        }

        if (total >= MinProjectileDamage && _timing.CurTime >= _nextImpact)
            Apply(grid, point, total / MinProjectileDamage, stress);
    }

    private void RecordHullHit(EntityUid grid, GridStructuralStressComponent stress, float damage, float? direction)
    {
        var hits = stress.HullHits;
        var now = _timing.CurTime;
        var strength = (byte) Math.Clamp(MathF.Sqrt(damage / MinProjectileDamage) * 255f, 1f, 255f);
        byte? angle = direction is { } radians ? (byte) ((int) MathF.Round(radians * 256f / MathF.Tau) & 255) : null;
        if (hits.Count > 0 && (now - hits[^1].Time).TotalSeconds < 0.1)
        {
            var last = hits[^1];
            if (last.PenetrationAngle != null && angle == null || last.PenetrationAngle.HasValue == angle.HasValue && last.Strength >= strength)
                return;
            hits.RemoveAt(hits.Count - 1);
        }
        if (hits.Count >= 8)
            hits.RemoveAt(0);
        hits.Add(new(GetNetEntity(grid), stress.LastImpact, now, strength, angle));
    }

    public void Explosion(float intensity, Dictionary<EntityUid, ExplosionGridTileFlood> grids)
    {
        if (intensity < 200f)
            return;

        var major = intensity >= MinExplosionIntensity && _timing.CurTime >= _nextImpact;
        foreach (var (grid, flood) in grids)
        {
            if (flood.TileLists.Count == 0 || TerminatingOrDeleted(grid))
                continue;

            var firstTiles = flood.TileLists[flood.TileLists.Keys.Min()];
            var position = _maps.GridTileToWorld(grid, flood.Grid.Comp, firstTiles[0]);
            var stress = AddStress(grid, position, intensity / 8000f);
            if (major)
                Apply(grid, position, intensity / MinExplosionIntensity, stress);
        }
    }

    private GridStructuralStressComponent AddStress(EntityUid grid, MapCoordinates point, float amount)
    {
        var stress = EnsureComp<GridStructuralStressComponent>(grid);
        stress.LastImpact = _transform.ToCoordinates(grid, point).Position;
        stress.Stress = Math.Clamp(stress.Stress + amount, 0f, 1f);
        if (stress.NextResponse == TimeSpan.Zero)
            stress.NextResponse = _timing.CurTime + TimeSpan.FromSeconds(0.65f);
        return stress;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<GridStructuralStressComponent>();
        while (query.MoveNext(out var grid, out var stress))
        {
            if (stress.Contacts.Count > 0)
                SendShieldContacts(grid, stress);

            while (stress.HullHits.Count > 0 && (now - stress.HullHits[0].Time).TotalSeconds > 0.8)
                stress.HullHits.RemoveAt(0);
            stress.Stress = MathF.Max(0f, stress.Stress - frameTime / RecoverySeconds);
            if (stress.Stress <= 0f && stress.HullHits.Count == 0 && now >= stress.NextShieldSound && now >= stress.SpallWindow)
            {
                RemCompDeferred<GridStructuralStressComponent>(grid);
                continue;
            }

            if (stress.Stress < 0.12f || now < stress.NextResponse)
                continue;

            var level = stress.Stress;
            stress.NextResponse = now + TimeSpan.FromSeconds(MathHelper.Lerp(9f, 4f, level) + _random.NextFloat());
            var listeners = Filter.BroadcastGrid(grid);
            if (listeners.Count == 0)
                continue;

            var sound = level switch
            {
                < 0.35f => "MetalThud",
                < 0.65f => "MetalScrape",
                _ => CreakSound,
            };
            var volume = MathHelper.Lerp(-18f, -5f, level) + (sound == CreakSound ? 9f : 0f);
            var parameters = AudioParams.Default.WithVolume(volume).WithPitchScale(0.8f);
            _audio.PlayGlobal(new SoundCollectionSpecifier(sound), listeners, true, parameters);

            if (level >= 0.3f)
            {
                var point = _transform.ToMapCoordinates(new EntityCoordinates(grid, stress.LastImpact));
                Flicker(grid, point, 7f + 13f * level, 0.65f + level * 1.8f, level);
            }
        }
    }

    private void Apply(EntityUid grid, MapCoordinates position, float strength, GridStructuralStressComponent stress)
    {
        var scale = Math.Clamp(MathF.Log2(strength) / 3f, 0f, 1f);
        var radius = MathHelper.Lerp(10f, 36f, scale);
        var affected = Flicker(grid, position, radius, MathHelper.Lerp(1.5f, 4f, scale), MathF.Max(0.7f, stress.Stress));
        var listeners = Filter.BroadcastGrid(grid);
        if (listeners.Count > 0)
        {
            var parameters = AudioParams.Default.WithVolume(MathHelper.Lerp(-6f, 0f, scale));
            _audio.PlayGlobal(new SoundCollectionSpecifier(ImpactSound), listeners, true, parameters.AddVolume(-5f));
            _audio.PlayGlobal(new SoundCollectionSpecifier(CreakSound), listeners, true, parameters.AddVolume(7f));
            affected = true;
        }

        if (affected)
        {
            _nextImpact = _timing.CurTime + TimeSpan.FromSeconds(CooldownSeconds);
            stress.NextResponse = _nextImpact;
        }
    }

    private bool Flicker(EntityUid grid, MapCoordinates position, float radius, float seconds, float level)
    {
        var affected = false;
        var count = 1 + (int) (level * 4f);
        var remaining = count;
        foreach (var (uid, light) in _lookup.GetEntitiesInRange<PoweredLightComponent>(position, radius, LookupFlags.StaticSundries))
        {
            if (!light.CurrentLit || Transform(uid).GridUid != grid || HasComp<BlinkingPoweredLightComponent>(uid))
                continue;

            AddComp<BlinkingPoweredLightComponent>(uid).StopBlinkingTime =
                _timing.CurTime + TimeSpan.FromSeconds(seconds * _random.NextFloat(0.65f, 1f));
            affected = true;
            if (remaining == 0)
                continue;

            remaining--;
            var point = _transform.GetMapCoordinates(uid);
            var local = _transform.ToCoordinates(grid, point);
            SendLocalEffect(grid, point, GridImpactKind.Sparks, 0.5f + 0.5f * level, local.Position, -MathF.PI / 2);
        }
        if (remaining == count)
        {
            var local = _transform.ToCoordinates(grid, position);
            SendLocalEffect(grid, position, GridImpactKind.Sparks, level, local.Position, -MathF.PI / 2);
        }
        return affected;
    }

    private void SendLocalEffect(EntityUid grid, MapCoordinates point, GridImpactKind kind, float strength, Vector2 local, float angle)
    {
        var filter = Filter.Empty().AddInRange(point, 24f);
        if (filter.Count > 0)
            RaiseNetworkEvent(new GridImpactEvent(GetNetEntity(grid), kind, strength, local, angle), filter);
    }
}
