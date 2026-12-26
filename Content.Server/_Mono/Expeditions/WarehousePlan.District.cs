using System.Numerics;
using System.Threading.Tasks;
using Content.Shared._Mono.Expeditions;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private FreightSite? _site;
    public List<Vector2i>? PatrolRoute;
    public int? RadiusOverride;

    private async Task District(FreightDistrictDunGen district, int west, int east, int southEdge, int northEdge, Func<Task> suspend)
    {
        var radius = RadiusOverride ?? district.Radius;
        var step = district.PatrolStep;
        var patrol = PatrolRoute = new List<Vector2i>();
        var stops = new List<(List<Vector2i> Road, Vector2i Normal)>();
        var caches = new List<(Vector2i Road, Vector2i Normal)>();
        var salvage = new List<Vector2i>();
        var mirror = random.Next(2) == 0 ? 1 : -1;
        var clinic = random.Next(2) == 0 ? 1 : -1;
        var north = new Vector2i(random.Next(-14, 15), random.Next(radius * 2 / 3, radius * 3 / 4));
        var south = new Vector2i(random.Next(-14, 15), -random.Next(radius * 2 / 3, radius * 3 / 4));
        for (var side = -1; side <= 1; side += 2)
        {
            var dx = side * mirror;
            var row = side > 0 ? north : south;
            var opposite = side > 0 ? south : north;
            var column = new Vector2i(dx * random.Next(radius * 3 / 4, radius * 5 / 6), random.Next(-14, 15));
            var angle = random.Next(42, 54) * Math.PI / 180;
            var center = new Vector2i(dx * (int)((radius - 40) * Math.Cos(angle)), side * (int)((radius - 40) * Math.Sin(angle)));
            var horizontal = new Vector2i(dx, 0);
            var vertical = new Vector2i(0, side);
            var x = dx < 0 ? west : east;
            var y = side < 0 ? southEdge : northEdge;
            var turnX = ExitOffset(west, east, row.X, Math.Abs(row.Y - y));
            var turnY = ExitOffset(southEdge, northEdge, column.Y, Math.Abs(column.X - x));
            stops.Add((Approach(new Vector2i(turnX, y), row, vertical), horizontal));
            stops.Add((Approach(new Vector2i(x, turnY), column, horizontal), -vertical));

            var near = center - horizontal * 20;
            var far = center + horizontal * 20;
            caches.Add((Curve(row, row + horizontal * 22, near - horizontal * 16, near, step), -vertical));
            Curve(near, center, center, far, step);
            caches.Add((Curve(far, far + horizontal * 22, column + vertical * 40, column, step), -horizontal));
            var turnout = Curve(column, column - vertical * random.Next(radius / 3, radius / 2),
                opposite + horizontal * random.Next(radius / 3, radius / 2), opposite, step);
            PullOff(turnout, dx, -side, salvage);

            if (side == clinic)
                Clinic(center, district);
            else
                Camp(center, district);
            await suspend();
        }

        if ((patrol[0] - patrol[^1]).LengthSquared < step * step / 2)
            patrol.RemoveAt(patrol.Count - 1);

        foreach (var tile in salvage)
            Add(tile.X, tile.Y, Pick(district.Salvage));
        Roadside(district, stops, caches);
    }

    private int ExitOffset(int low, int high, int target, int distance)
    {
        var swing = (distance - 10) * 2 / 3;
        var sign = random.Next(2) == 0 ? 1 : -1;
        if (swing + sign * target < 14)
            sign = -sign;
        var extent = sign < 0 ? -low : high;
        return sign * random.Next(14, Math.Min(extent * 2 / 3, swing + sign * target) + 1);
    }

    private List<Vector2i> Approach(Vector2i junction, Vector2i end, Vector2i direction)
    {
        var lateral = new Vector2i(-direction.Y, direction.X);
        var length = random.Next(5, 10);
        for (var lane = -2; lane <= 2; lane++)
        {
            var shoulder = Math.Abs(lane) == 2;
            var paved = shoulder ? 2 : length - random.Next(1, 4);
            var last = shoulder ? random.Next(4, length + 1) : length;
            for (var i = 2; i <= last; i++)
            {
                var tile = origin + junction + direction * i + lateral * lane;
                Floors[tile] = i <= paved ? style.Road : style.Gravel;
            }
        }

        var start = junction + direction * length;
        Route(origin + junction, origin + start, true);
        var run = Math.Abs(direction.X == 0 ? end.Y - start.Y : end.X - start.X);
        var first = start + direction * (run / 3) + lateral * random.Next(-5, 6);
        var second = end - direction * (run / 4) + lateral * random.Next(-9, 10);
        var frontage = new List<Vector2i>();
        Curve(start, first, second, end, gravel: random.Next(4, 10), frontage: frontage);
        return frontage;
    }

    private Vector2i Curve(Vector2i start, Vector2i first, Vector2i second, Vector2i end, int patrolStep = 0,
        int gravel = 0, List<Vector2i>? frontage = null)
    {
        var longest = Math.Max(Vector2.Distance(start, first), Math.Max(Vector2.Distance(first, second), Vector2.Distance(second, end)));
        var steps = 4 * (int) MathF.Ceiling(longest);
        var middle = start;
        var last = start;
        Vector2i? previous = null;
        for (var i = 0; i <= steps; i++)
        {
            var t = (float) i / steps;
            var u = 1f - t;
            var point = (Vector2) start * (u * u * u) + (Vector2) first * (3 * u * u * t) +
                        (Vector2) second * (3 * u * t * t) + (Vector2) end * (t * t * t);
            var center = new Vector2i((int) MathF.Round(point.X), (int) MathF.Round(point.Y));
            if (i == steps / 2)
                middle = center;
            if (center == previous)
                continue;

            previous = center;
            if ((center - last).LengthSquared >= 36)
            {
                Route(origin + last, origin + center, true);
                last = center;
            }
            if (patrolStep > 0 && PatrolRoute is { } route &&
                (route.Count == 0 || (origin + center - route[^1]).LengthSquared >= patrolStep * patrolStep))
                route.Add(origin + center);

            if (frontage != null && t is >= 0.2f and <= 0.8f)
                frontage.Add(center);
            var surface = gravel > 0 && (center - start).LengthSquared < gravel * gravel ? style.Gravel : style.Track;
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
                Floors.TryAdd(At(center.X + x, center.Y + y), surface);
        }

        Route(origin + last, origin + end, true);
        return middle;
    }

    private void PullOff(Vector2i bend, int dx, int dy, List<Vector2i> salvage)
    {
        var x = bend.X + 5 * dx;
        var y = bend.Y + 5 * dy;
        Pave(x - 6, x + 6, y - 5, y + 5);
        Fixtures.Add(At(x - 4 * dx, y + 2 * dy), style.LightPost);
        Fixtures.Add(At(x + 3 * dx, y - 3 * dy), style.Machine);
        Add(x + 2 * dx, y - 3 * dy, Pick(style.Tires));
        Stage(x - 2 * dx, y + dy, dx, dy, y > 0);
        for (var i = 1; i <= 3; i++)
        {
            Fixtures.Add(At(x + i * dx, y + 3 * dy), style.EndTable);
            salvage.Add(new Vector2i(x + i * dx, y + 3 * dy));
        }
        for (var i = -3; i <= 3; i++)
            Fixtures.Add(At(x + dx * i, y + 4 * dy), style.Fence);
    }

    private void Pave(int left, int right, int bottom, int top)
    {
        for (var x = left; x <= right; x++)
        for (var y = bottom; y <= top; y++)
        {
            var roadside = Floors.GetValueOrDefault(At(x, y - 1)) == style.Track ||
                           Floors.GetValueOrDefault(At(x, y + 1)) == style.Track;
            Floors.TryAdd(At(x, y), roadside ? style.Verge : style.Yard);
        }
    }
}
