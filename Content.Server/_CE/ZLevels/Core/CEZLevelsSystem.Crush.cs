using System.Numerics;
using Content.Server._CE.ZLevels.Core.Components;
using Content.Shared.Explosion;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Server._CE.ZLevels.Core;

public sealed partial class CEZLevelsSystem
{
    private static readonly ProtoId<ExplosionPrototype> GridImpact = "CEGridImpact";

    private float VerticalSpeed(EntityUid? grid) =>
        TryComp<CEZGridFallerComponent>(grid, out var faller) ? faller.Velocity : 0f;

    /// <summary>
    /// Did you make absolutely sure there wasn't anything under you when you landed?
    /// </summary>
    internal bool CollectCrushTiles(Entity<MapGridComponent> first, Entity<MapGridComponent> second,
        Dictionary<EntityUid, HashSet<Vector2i>> impacts)
    {
        var toFirst = _transform.GetWorldMatrix(second.Owner) * _transform.GetInvWorldMatrix(first.Owner);
        var toSecond = _transform.GetWorldMatrix(first.Owner) * _transform.GetInvWorldMatrix(second.Owner);
        var bounds = toFirst.TransformBox(second.Comp.LocalAABB).Intersect(first.Comp.LocalAABB);
        var overlap = false;
        foreach (var tile in _map.GetLocalTilesIntersecting(first.Owner, first.Comp, bounds))
        {
            var count = WriteTileFootprint(tile, first.Comp.TileSize, toSecond, _shipGroundFootprint);
            var hull = _shipGroundFootprint.AsSpan(0, count);
            foreach (var other in _map.GetLocalTilesIntersecting(second.Owner, second.Comp, GetFootprintBounds(hull)))
            {
                var otherCount = WriteTileFootprint(other, second.Comp.TileSize, Matrix3x2.Identity, _groundFootprint);
                if (!TryGetWallContact(hull, 0f, _groundFootprint.AsSpan(0, otherCount), 0f, out var contact) ||
                    contact.Depth <= WallPenetrationDeadZone)
                    continue;

                impacts.GetOrNew(first.Owner).Add(tile.GridIndices);
                impacts.GetOrNew(second.Owner).Add(other.GridIndices);
                overlap = true;
            }
        }

        return overlap;
    }

    /// <summary>
    /// No, Zed, I did not.
    /// </summary>
    private void QueueImpacts(Dictionary<EntityUid, HashSet<Vector2i>> impacts, float relativeSpeed)
    {
        const float slope = 8f;
        const float peak = 12f;
        var radius = MathF.Min(4f, 1f + MathF.Abs(relativeSpeed) / 0.6f);
        var intensity = MathF.Max(peak, _explosion.RadiusToIntensity(radius, slope, peak));
        foreach (var (uid, tiles) in impacts)
        {
            if (!TryComp<MapGridComponent>(uid, out var grid))
                continue;

            _explosion.QueueGridImpacts((uid, grid), tiles, GridImpact, intensity, slope, peak);
        }
    }
}
