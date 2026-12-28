using System.Numerics;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._Mono.Crocus;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Content.Server.Weapons.Ranged.Systems;

public sealed partial class GunSystem
{
    private void PlayGunshot(EntityUid gun, EntityUid? shooter, MapCoordinates origin, SoundSpecifier? sound,
        byte profile, bool spread)
    {
        if (sound == null)
            return;

        if ((profile & InfantryShotVisualProfilePrototype.Suppressed) != 0 || !HasComp<ActorComponent>(shooter) ||
            Transform(gun).MapUid is not { } map || !TryComp<CEZMapComponent>(map, out var level) ||
            !HasComp<CrocusCloudComponent>(level.NetworkUid) || !ProtoManager.TryIndex(CrocusAmbiencePrototype.Settings, out var settings))
        {
            Audio.PlayPredicted(sound, gun, shooter);
            return;
        }

        SoundSpecifier report;
        if (profile == (byte) InfantryShotStyle.Heavy || spread && profile == (byte) InfantryShotStyle.Standard)
            report = settings.DistantHeavyShot;
        else if (profile == (byte) InfantryShotStyle.Standard)
            report = settings.DistantShot;
        else if (MetaData(gun).EntityPrototype is { } prototype && settings.Launchers.Contains(prototype.ID))
            report = settings.DistantLaunch;
        else
        {
            Audio.PlayPredicted(sound, gun, shooter);
            return;
        }

        var threshold = MathF.Min(settings.CloseGunfireRange, sound.Params.MaxDistance);
        var range = report.Params.MaxDistance;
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

        if (near != null)
            Audio.PlayEntity(sound, near, gun, true);
        if (far != null)
            Audio.PlayStatic(report, far, new EntityCoordinates(map, origin.Position), true);
    }
}
