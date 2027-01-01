using System.Numerics;
using Content.Server._CE.ZLevels.Core;
using Content.Server._Mono.Expeditions;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._Mono.Crocus;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Spawners;

namespace Content.Server.Weapons.Ranged.Systems;

public sealed partial class GunSystem
{
    [Dependency] private CEZLevelsSystem _shotLevels = default!;

    private bool DistrictPatrol(EntityUid? shooter, EntityUid network)
    {
        return HasComp<ExpeditionSoldierComponent>(shooter) &&
            _shotLevels.TryGetMapAtDepth(network, 0, out var street) && HasComp<DistrictStackComponent>(street);
    }

    private void PlayGunshot(EntityUid gun, EntityUid? shooter, MapCoordinates origin, SoundSpecifier? sound,
        byte profile, bool spread)
    {
        if (sound == null)
            return;

        if ((profile & InfantryShotVisualProfilePrototype.Suppressed) != 0 ||
            Transform(gun).MapUid is not { } map || !TryComp<CEZMapComponent>(map, out var level) ||
            !HasComp<CrocusCloudComponent>(level.NetworkUid) ||
            !HasComp<ActorComponent>(shooter) && !DistrictPatrol(shooter, level.NetworkUid) ||
            !ProtoManager.TryIndex(CrocusAmbiencePrototype.Settings, out var settings))
        {
            Audio.PlayPredicted(sound, gun, shooter);
            return;
        }

        SoundSpecifier? reportOverride;
        if (profile == (byte) InfantryShotStyle.Heavy || spread && profile == (byte) InfantryShotStyle.Standard)
            reportOverride = settings.DistantHeavyShot;
        else if (profile == (byte) InfantryShotStyle.Standard)
            reportOverride = null;
        else if (MetaData(gun).EntityPrototype is { } prototype && settings.Launchers.Contains(prototype.ID))
            reportOverride = settings.DistantLaunch;
        else
        {
            Audio.PlayPredicted(sound, gun, shooter);
            return;
        }

        var threshold = MathF.Min(settings.CloseGunfireRange, sound.Params.MaxDistance);
        var range = reportOverride?.Params.MaxDistance ?? settings.DistantShot.MaxDistance;
        Filter? near = null;
        Filter? far = null;
        var listeners = EntityQueryEnumerator<ActorComponent, TransformComponent>();
        while (listeners.MoveNext(out var listener, out var actor, out var xform))
        {
            if (listener == shooter || xform.MapUid is not { } listenerMap)
                continue;

            var distanceSquared = Vector2.DistanceSquared(origin.Position, _transform.GetWorldPosition(xform));
            if (distanceSquared > range * range)
                continue;

            if (listenerMap != map)
            {
                if (!TryComp<CEZMapComponent>(listenerMap, out var other) || other.NetworkUid != level.NetworkUid)
                    continue;

                var offset = level.Depth - other.Depth;
                if (offset > 1 || offset < -CESharedZLevelsSystem.MaxZLevelsBelowRendering)
                    continue;

                distanceSquared += offset * offset;
            }

            if (distanceSquared < threshold * threshold)
                (near ??= Filter.Empty()).AddPlayer(actor.PlayerSession);
            else if (distanceSquared <= range * range)
                (far ??= Filter.Empty()).AddPlayer(actor.PlayerSession);
        }

        ResolvedSoundSpecifier? shot = null;
        if (near != null)
        {
            shot = Audio.ResolveSound(sound);
            Audio.PlayEntity(shot, near, gun, true, sound.Params);
        }

        if (far == null)
            return;

        var location = new EntityCoordinates(map, origin.Position);
        if (reportOverride != null)
        {
            Audio.PlayStatic(reportOverride, far, location, true);
            return;
        }

        var parameters = settings.DistantShot;
        parameters.Volume += sound.Params.Volume;
        parameters.Pitch *= sound.Params.Pitch;
        parameters.Variation = sound.Params.Variation ?? parameters.Variation;
        if (Audio.PlayStatic(shot ?? Audio.ResolveSound(sound), far, location, true, parameters) is not { } audio)
            return;

        AddComp<CrocusDistantShotComponent>(audio.Entity);
        if (TryComp<TimedDespawnComponent>(audio.Entity, out var despawn))
            despawn.Lifetime = MathF.Min(despawn.Lifetime, settings.DistantShotDuration);
    }
}
