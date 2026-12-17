using System.Linq;
using Content.Server.Explosion.EntitySystems;
using Content.Shared.Damage;
using Content.Shared.Light.Components;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Grid;

public sealed partial class GridImpactEffectsSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private const string ImpactSound = "ShuttleImpactSound";
    private const string CreakSound = "MonoCreakingAmbience";
    private const float CooldownSeconds = 7f;
    private const float MinProjectileDamage = 8000f;
    private const float MinExplosionIntensity = 2000f;

    private TimeSpan _nextImpact;

    public void Projectile(EntityUid grid, EntityUid projectile, MapCoordinates? position, DamageSpecifier damageSpec)
    {
        if (_timing.CurTime < _nextImpact)
            return;

        var damage = damageSpec.DamageDict;
        damage.TryGetValue("Structural", out var structural);
        damage.TryGetValue("Blunt", out var blunt);
        damage.TryGetValue("Piercing", out var piercing);
        var total = (structural + blunt + piercing).Float();
        if (total < MinProjectileDamage)
            return;

        Apply(grid, position ?? _transform.GetMapCoordinates(projectile), total / MinProjectileDamage);
    }

    public void Explosion(float intensity, Dictionary<EntityUid, ExplosionGridTileFlood> grids)
    {
        if (_timing.CurTime < _nextImpact || intensity < MinExplosionIntensity)
            return;

        foreach (var (grid, flood) in grids)
        {
            if (flood.TileLists.Count == 0)
                continue;

            var firstTiles = flood.TileLists[flood.TileLists.Keys.Min()];
            var position = _maps.GridTileToWorld(grid, flood.Grid.Comp, firstTiles[0]);
            Apply(grid, position, intensity / MinExplosionIntensity);
        }
    }

    private void Apply(EntityUid grid, MapCoordinates position, float strength)
    {
        var scale = Math.Clamp(MathF.Log2(strength) / 3f, 0f, 1f);
        var radius = MathHelper.Lerp(10f, 36f, scale);
        var until = _timing.CurTime + TimeSpan.FromSeconds(MathHelper.Lerp(1.5f, 4f, scale));
        var affected = false;
        foreach (var (uid, light) in _lookup.GetEntitiesInRange<PoweredLightComponent>(position, radius, LookupFlags.StaticSundries))
        {
            if (!light.CurrentLit || Transform(uid).GridUid != grid || HasComp<BlinkingPoweredLightComponent>(uid))
                continue;

            AddComp<BlinkingPoweredLightComponent>(uid).StopBlinkingTime = until;
            affected = true;
        }

        var listeners = Filter.BroadcastGrid(grid);
        if (listeners.Count > 0)
        {
            var parameters = AudioParams.Default.WithVolume(MathHelper.Lerp(-6f, 0f, scale));
            _audio.PlayGlobal(new SoundCollectionSpecifier(ImpactSound), listeners, true, parameters.AddVolume(-5f));
            _audio.PlayGlobal(new SoundCollectionSpecifier(CreakSound), listeners, true, parameters);
            affected = true;
        }

        if (affected)
            _nextImpact = _timing.CurTime + TimeSpan.FromSeconds(CooldownSeconds);
    }
}
