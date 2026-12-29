using System.Numerics;
using Content.Shared._Mono.Weapons.Ranged.Components; // Mono
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Utility;

namespace Content.Shared.Weapons.Hitscan.Systems;

public sealed partial class HitscanBasicVisualsSystem : EntitySystem
{
    [Dependency] private SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HitscanBasicVisualsComponent, HitscanRaycastFiredEvent>(OnHitscanHit, before: [ typeof(HitscanReflectSystem) ]);
    }

    private void OnHitscanHit(Entity<HitscanBasicVisualsComponent> hitscan, ref HitscanRaycastFiredEvent args)
    {
        // Mono Start
        var shaderMuzzle = HasComp<InfantryRoundComponent>(hitscan.Owner) &&
                           TryComp<InfantryGunVisualsComponent>(args.Gun, out var visuals) &&
                           (visuals.MuzzleStyle ?? visuals.Style) != InfantryShotStyle.None;
        if (GetEffects(in args, hitscan.Comp, shaderMuzzle) is not { } effects)
            return;

        var viewers = Filter.Pvs(args.FromCoordinates, entityMan: EntityManager);
        if (args.OtherSide is { } other)
            viewers.AddPlayersByPvs(other, entManager: EntityManager);
        if (args.PredictedVisuals && TryComp<ActorComponent>(args.Shooter, out var actor))
            viewers.RemovePlayer(actor.PlayerSession);

        RaiseNetworkEvent(effects, viewers);
    }

    public SharedGunSystem.HitscanEvent? GetEffects(in HitscanRaycastFiredEvent args, HitscanBasicVisualsComponent hitscan, bool shaderMuzzle)
    {
        var fromCoordinates = args.FromCoordinates;
        var distance = args.DistanceTried;
        var shotAngle = args.ShotDirection.ToAngle();
        var fromOpening = args.FromOpening;
        var toOpening = args.ToOpening;
        if (distance == 0 && !fromOpening)
            return null;
        // Mono End

        var sprites = new List<(NetCoordinates coordinates, Angle angle, SpriteSpecifier sprite, float scale)>();
        var fromXform = Transform(fromCoordinates.EntityId);

        // We'll get the effects relative to the grid / map of the firer
        // Look you could probably optimise this a bit with redundant transforms at this point.

        var gridUid = fromXform.GridUid;
        if (gridUid != fromCoordinates.EntityId && TryComp(gridUid, out TransformComponent? gridXform))
        {
            var (_, gridRot, gridInvMatrix) = _transform.GetWorldPositionRotationInvMatrix(gridXform);
            var map = _transform.ToMapCoordinates(fromCoordinates);
            fromCoordinates = new EntityCoordinates(gridUid.Value, Vector2.Transform(map.Position, gridInvMatrix));
            shotAngle -= gridRot;
        }
        else
        {
            shotAngle -= _transform.GetWorldRotation(fromXform);
        }

        // Mono Start
        if (distance >= 1f || fromOpening)
        {
            if (!fromOpening && !shaderMuzzle && hitscan.MuzzleFlash != null)
            {
                var coords = fromCoordinates.Offset(shotAngle.ToVec().Normalized() / 2);
                var netCoords = GetNetCoordinates(coords);

                sprites.Add((netCoords, shotAngle, hitscan.MuzzleFlash, 1f));
            }

            if (hitscan.TravelFlash != null)
            {
                var start = fromOpening ? 0f : 1f;
                var end = toOpening ? distance : distance - 0.5f;
                if (end > start || !fromOpening && !toOpening)
                {
                    var coords = fromCoordinates.Offset(shotAngle.ToVec() * (start + end) / 2);
                    sprites.Add((GetNetCoordinates(coords), shotAngle, hitscan.TravelFlash, end - start));
                }
            }
        }

        if (!toOpening && hitscan.ImpactFlash != null)
        {
            var coords = fromCoordinates.Offset(shotAngle.ToVec() * distance);
            var netCoords = GetNetCoordinates(coords);

            sprites.Add((netCoords, shotAngle.FlipPositive(), hitscan.ImpactFlash, 1f));
        }

        return sprites.Count == 0 ? null : new SharedGunSystem.HitscanEvent { Sprites = sprites };
        // Mono End
    }
}
