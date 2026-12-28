using System.Numerics;
using Content.Shared._Mono.Hangars;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;

namespace Content.Server.Shuttles.Systems;

public sealed partial class DockingSystem
{
    private bool BerthBlocked(List<Entity<MapGridComponent>> grids, EntityUid target, EntityUid shuttle,
        Vector2 position, Angle rotation, FixturesComponent fixtures)
    {
        foreach (var grid in grids)
        {
            if (grid.Owner == target || grid.Owner == shuttle)
                continue;

            if (!HasComp<HangarDeckComponent>(grid.Owner))
                return true;

            var (_, angle, _, inverse) = _transform.GetWorldPositionRotationMatrixWithInv(grid.Owner);
            var local = Matrix3Helpers.CreateTransform(position, rotation) * inverse;
            if (!ValidSpawn(grid, local, rotation - angle, fixtures, false))
                return true;
        }

        return false;
    }
}
