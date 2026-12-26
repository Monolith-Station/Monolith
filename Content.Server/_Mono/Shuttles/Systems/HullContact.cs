using System.Numerics;
using Robust.Shared.Physics;

namespace Content.Server._Mono.Shuttles.Systems;

internal record struct HullContact(
    Vector2 Point,
    Vector2 Normal,
    Vector2 LocalA,
    Vector2 LocalB,
    Vector2i TileA,
    Vector2i TileB,
    float Speed,
    float Mass,
    bool Resolved,
    EntityUid GridA,
    EntityUid GridB) : IComparable<HullContact>
{
    public float Strength => Speed * Speed * Mass;

    public int CompareTo(HullContact other)
    {
        var order = (GridA, GridB, -Strength).CompareTo((other.GridA, other.GridB, -other.Strength));
        if (order != 0)
            return order;

        order = (TileA.X, TileA.Y, TileB.X, TileB.Y, !Resolved)
            .CompareTo((other.TileA.X, other.TileA.Y, other.TileB.X, other.TileB.Y, !other.Resolved));
        if (order != 0)
            return order;

        order = (Point.X, Point.Y, Normal.X, Normal.Y, Speed, Mass)
            .CompareTo((other.Point.X, other.Point.Y, other.Normal.X, other.Normal.Y, other.Speed, other.Mass));
        return order != 0 ? order : (LocalA.X, LocalA.Y, LocalB.X, LocalB.Y)
            .CompareTo((other.LocalA.X, other.LocalA.Y, other.LocalB.X, other.LocalB.Y));
    }

    public bool SharesTile(HullContact other) => TileA == other.TileA || TileB == other.TileB;

    public static Vector2 OrientNormal(Vector2 normal, Vector2 centerA, Vector2 centerB)
    {
        var length = normal.Length();
        if (!float.IsFinite(length) || length <= 0f)
            return Vector2.Zero;

        return normal / (Vector2.Dot(centerB - centerA, normal) < 0f ? -length : length);
    }

    public static Vector2i ContactTile(Vector2 local, Box2 bounds, ushort size)
    {
        var inside = bounds.Enlarged(-2f * PhysicsConstants.PolygonRadius).ClosestPoint(local) / size;
        return new Vector2i((int) MathF.Floor(inside.X), (int) MathF.Floor(inside.Y));
    }

    public static Vector2 PointVelocity(Vector2 velocity, float angularVelocity, Vector2 arm)
    {
        return velocity + Vector2Helpers.Cross(angularVelocity, arm);
    }

    public static float InverseMass(float inverseMass, float inverseInertia, Vector2 arm, Vector2 normal)
    {
        if (inverseMass <= 0f)
            return 0f;

        var torque = Vector2Helpers.Cross(arm, normal);
        return inverseMass + torque * torque * inverseInertia;
    }

    public static bool Qualifies(float speed, float inverse, float minSpeed, float minInertia)
    {
        return speed > 0f && float.IsFinite(speed) && inverse > 0f && float.IsFinite(inverse) &&
               (speed >= minSpeed || speed >= minInertia * inverse);
    }

    public static (float A, float B) Transfer(float energyScale, float massA, float massB, float bias)
    {
        var total = massA + massB;
        if (massA <= 0f || massB <= 0f || !float.IsFinite(total))
            return default;

        var shift = Math.Clamp(bias, 0f, 1f) * (massB - massA) / total;
        return (energyScale * massB * (1f + shift), energyScale * massA * (1f - shift));
    }
}
