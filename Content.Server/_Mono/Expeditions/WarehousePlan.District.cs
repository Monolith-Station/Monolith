using System.Numerics;
using Content.Shared._Mono.Expeditions;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private FreightSite? _site;
    public List<Vector2i>? PatrolRoute;

    private void District(FreightDistrictDunGen district, int west, int east, int southEdge, int northEdge, int cross)
    {
        var radius = district.Radius;
        var step = district.PatrolStep;
        var patrol = PatrolRoute = new List<Vector2i>();
        var stops = new List<(Vector2i Road, Vector2i Normal)>();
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
            stops.Add((Approach(new Vector2i(cross, side < 0 ? southEdge : northEdge), row, vertical), horizontal));
            stops.Add((Approach(new Vector2i(dx < 0 ? west : east, 0), column, horizontal), -vertical));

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
        }

        if ((patrol[0] - patrol[^1]).LengthSquared < step * step / 2)
            patrol.RemoveAt(patrol.Count - 1);

        foreach (var tile in salvage)
            Add(tile.X, tile.Y, Pick(district.Salvage));
        Roadside(district, stops, caches);
    }

    private Vector2i Approach(Vector2i start, Vector2i end, Vector2i direction)
    {
        var lateral = new Vector2i(-direction.Y, direction.X);
        for (var i = 0; i < 5; i++)
        {
            start += direction;
            for (var lane = -1; lane <= 1; lane++)
                Floors[origin + start + lateral * lane] = style.Track;
        }

        var bend = lateral * (random.Next(2) == 0 ? 1 : -1);
        var third = (end - start) / 3;
        return Curve(start, start + third + bend * random.Next(6, 17), end - third - bend * random.Next(6, 17), end);
    }

    private Vector2i Curve(Vector2i start, Vector2i first, Vector2i second, Vector2i end, int patrolStep = 0)
    {
        var longest = Math.Max(Vector2.Distance(start, first), Math.Max(Vector2.Distance(first, second), Vector2.Distance(second, end)));
        var steps = 4 * (int) MathF.Ceiling(longest);
        var middle = start;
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
            if (patrolStep > 0 && PatrolRoute is { } route &&
                (route.Count == 0 || (origin + center - route[^1]).LengthSquared >= patrolStep * patrolStep))
                route.Add(origin + center);

            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
                Floors.TryAdd(At(center.X + x, center.Y + y), style.Track);
        }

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
