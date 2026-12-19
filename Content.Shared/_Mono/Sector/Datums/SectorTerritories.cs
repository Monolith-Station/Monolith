using System.Numerics;

namespace Content.Shared._Mono.Sector.Datums;

public sealed class SectorTerritories
{
    private List<(Vector2 Center, float Radius)> _sites = [];
    private List<Vector2> _outline = [];
    private List<Vector2> _points = [];
    private List<Vector2> _clipped = [];
    private float _weightScale;

    public bool Update(List<SectorMapOutpostDto> sites)
    {
        var changed = _sites.Count != sites.Count;
        for (var i = 0; i < sites.Count && !changed; i++)
            changed = _sites[i].Center != sites[i].WorldPos || _sites[i].Radius != Reach(sites[i]);

        if (!changed)
            return false;

        _sites.Clear();
        _points.Clear();
        _outline.Clear();
        _weightScale = 1f;
        foreach (var site in sites)
        {
            var center = site.WorldPos;
            var r = Reach(site);
            var c = r * (MathF.Sqrt(2f) - 1f);
            _points.Add(center + new Vector2(r, c));
            _points.Add(center + new Vector2(c, r));
            _points.Add(center + new Vector2(-c, r));
            _points.Add(center + new Vector2(-r, c));
            _points.Add(center + new Vector2(-r, -c));
            _points.Add(center + new Vector2(-c, -r));
            _points.Add(center + new Vector2(c, -r));
            _points.Add(center + new Vector2(r, -c));

            foreach (var other in _sites)
            {
                if (r == other.Radius || center == other.Center)
                    continue;

                var combined = r + other.Radius;
                _weightScale = MathF.Min(_weightScale, Vector2.DistanceSquared(center, other.Center) / (combined * combined));
            }
            _sites.Add((center, r));
        }

        if (_points.Count == 0)
            return true;

        _points.Sort(static (a, b) => a.X == b.X ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        foreach (var point in _points)
            AddHullPoint(point, 0);

        var upperStart = _outline.Count - 1;
        for (var i = _points.Count - 2; i >= 0; i--)
            AddHullPoint(_points[i], upperStart);
        _outline.RemoveAt(_outline.Count - 1);
        return true;
    }

    private static float Reach(SectorMapOutpostDto site) => (Math.Max(0, site.SectorRadius) + 0.5f) * SectorGrid.CellSize;

    private void AddHullPoint(Vector2 point, int start)
    {
        while (_outline.Count >= start + 2 &&
               Vector2Helpers.Cross(_outline[^1] - _outline[^2], point - _outline[^1]) <= 0f)
            _outline.RemoveAt(_outline.Count - 1);

        _outline.Add(point);
    }

    private float Weight(int index) => _weightScale * _sites[index].Radius * _sites[index].Radius;

    public int? TerritoryAt(Vector2 world)
    {
        if (_outline.Count == 0)
            return null;

        var previous = _outline[^1];
        foreach (var point in _outline)
        {
            if (Vector2Helpers.Cross(point - previous, world - previous) < 0f)
                return null;
            previous = point;
        }

        var nearest = float.PositiveInfinity;
        int? result = null;
        for (var i = 0; i < _sites.Count; i++)
        {
            var distance = Vector2.DistanceSquared(world, _sites[i].Center) - Weight(i);
            if (distance >= nearest)
                continue;

            nearest = distance;
            result = i;
        }

        return result;
    }

    public Vector2[] GetRegion(int index)
    {
        var center = _sites[index].Center;
        var weight = Weight(index);
        _points.Clear();
        _points.AddRange(_outline);
        for (var j = 0; j < _sites.Count && _points.Count != 0; j++)
        {
            if (j == index)
                continue;

            var normal = _sites[j].Center - center;
            var bias = weight - Weight(j);
            if (normal == Vector2.Zero)
            {
                if (bias < 0f || bias == 0f && j < index)
                    return [];
                continue;
            }

            var limit = (normal.LengthSquared() + bias) * 0.5f;
            _clipped.Clear();
            var previous = _points[^1];
            var previousSide = Vector2.Dot(previous - center, normal) - limit;
            foreach (var current in _points)
            {
                var side = Vector2.Dot(current - center, normal) - limit;
                if ((side < 0f && previousSide > 0f) || (side > 0f && previousSide < 0f))
                    _clipped.Add(Vector2.Lerp(previous, current, previousSide / (previousSide - side)));
                if (side <= 0f)
                    _clipped.Add(current);

                previous = current;
                previousSide = side;
            }

            (_points, _clipped) = (_clipped, _points);
        }

        return _points.ToArray();
    }
}
