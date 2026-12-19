using System.Numerics;

namespace Content.Shared._Mono.Sector.Datums;

public static class SectorGrid
{
    public const float CellSize = 2048f;

    public static (int X, int Y) FromWorld(Vector2 world)
    {
        var x = (int)MathF.Floor(world.X / CellSize);
        var y = (int)MathF.Floor(world.Y / CellSize);
        return (x, y);
    }

    public static long ToKey(int x, int y) => ((long)x << 32) ^ (uint)y;

    public static long ToKey(Vector2 world)
    {
        var (x, y) = FromWorld(world);
        return ToKey(x, y);
    }

    public static Vector2 CellCenter(int x, int y) =>
        new((x + 0.5f) * CellSize, (y + 0.5f) * CellSize);

    public const float CornerRatio = 0.41421356f;

    public static float Reach(int radius) => (Math.Max(0, radius) + 0.5f) * CellSize;

    public static SectorMapOutpostDto? TerritoryAt(List<SectorMapOutpostDto> sites, Vector2 world)
    {
        var nearest = float.PositiveInfinity;
        SectorMapOutpostDto? result = null;
        foreach (var site in sites)
        {
            var delta = Vector2.Abs(site.WorldPos - world);
            var distance = delta.LengthSquared();
            if (distance >= nearest)
                continue;

            nearest = distance;
            var reach = Reach(site.SectorRadius);
            result = MathF.Max(delta.X, delta.Y) <= reach && delta.X + delta.Y <= (1f + CornerRatio) * reach
                ? site
                : null;
        }

        return result;
    }
}
