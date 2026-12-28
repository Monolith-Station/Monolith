using Content.Shared._Crescent.ShipShields;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using System.Numerics;
using Robust.Shared.Prototypes;
using System.Runtime.InteropServices;
using Robust.Client.GameObjects;

namespace Content.Client._Crescent.ShipShields;

public sealed class ShipShieldOverlay : Overlay
{
    private readonly FixtureSystem _fixture;
    private readonly SharedPhysicsSystem _physics;
    private readonly IEntityManager _entManager;
    private const string ShaderId = "MonoShipShieldField"; // Mono
    private ShaderInstance _fieldShader; // Mono
    private readonly List<DrawVertexUV2D> _verts = new(128); // Mono

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowWorld;

    public ShipShieldOverlay(IEntityManager entityManager, IPrototypeManager prototypeManager) // Mono
    {
        _entManager = entityManager;
        _fixture = _entManager.EntitySysManager.GetEntitySystem<FixtureSystem>();
        _physics = _entManager.EntitySysManager.GetEntitySystem<Robust.Client.Physics.PhysicsSystem>();
        _fieldShader = prototypeManager.Index<ShaderPrototype>(ShaderId).Instance(); // Mono

        ZIndex = 8;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;

        handle.UseShader(_fieldShader); // Mono

        var enumerator = _entManager.AllEntityQueryEnumerator<ShipShieldVisualsComponent, FixturesComponent, TransformComponent>();
        while (enumerator.MoveNext(out var uid, out var visuals, out var fixtures, out var xform))
        {

            if (xform.MapID != args.MapId)
                continue;

            var fixture = _fixture.GetFixtureOrNull(uid, "shield", fixtures);

            if (fixture is not { Shape: ChainShape chain })
                continue;

            // Mono: No need to draw the shield locally if its out of range.
            var transform = _physics.GetPhysicsTransform(uid, xform);
            var worldBounds = Box2.CenteredAround(transform.Position, Vector2.Zero); // Mono
            foreach (var vertex in chain.Vertices)
            {
                var worldPos = VertexToWorldPos(vertex, transform);
                worldBounds = worldBounds.ExtendToContain(worldPos);
            }
            if (!args.WorldAABB.Intersects(worldBounds))
                continue;

            DrawShield(handle, chain, transform, Texture.White, visuals.ShieldColor, _verts); // Mono
            _verts.Clear(); // Clear for next shield - Mono
        }
        handle.UseShader(null); // Mono
    }

    private void DrawShield(
        DrawingHandleWorld handle,
        ChainShape chain,
        Transform transform,
        Texture tex,
        Color color,
        List<DrawVertexUV2D> verts)
    {
        // The vertices of this fixture are defined relative to local position,
        // so we'll have to add them to this and then use the matrix to put them back in world position.
        // If "Transforms" ever get deprecated go ahead and check how DebugPHysicsSystem is drawing chains in this hellworld future

        // Mono Update: Just use transform.Position for world position already for corners

        var along = 0f; // Mono
        for (int i = 1; i < chain.Vertices.Length; i++) // Mono
        {
            // top left corner
            var leftVertex = VertexToWorldPos(chain.Vertices[i - 1], transform);

            // top right corner
            var rightVertex = VertexToWorldPos(chain.Vertices[i], transform);

            // bottom left corner
            var leftCorner = Corner(leftVertex, transform);

            // bottom right corner
            var rightCorner = Corner(rightVertex, transform);

            var next = along + Vector2.Distance(leftVertex, rightVertex); // Mono
            // Assemble 2 triangles.

            // Triangle one: top left, top right, bottom left
            // Mono
            verts.Add(new DrawVertexUV2D(leftVertex, new Vector2(along, 1)));
            verts.Add(new DrawVertexUV2D(rightVertex, new Vector2(next, 1)));
            verts.Add(new DrawVertexUV2D(leftCorner, new Vector2(along, 0)));

            // Triangle two: top right, bottom left, bottom right
            verts.Add(new DrawVertexUV2D(rightVertex, new Vector2(next, 1)));
            verts.Add(new DrawVertexUV2D(leftCorner, new Vector2(along, 0)));
            verts.Add(new DrawVertexUV2D(rightCorner, new Vector2(next, 0)));
            along = next;
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, texture: tex, CollectionsMarshal.AsSpan(verts), color);
    }

    private static Vector2 VertexToWorldPos(Vector2 vertexPos, Transform transform)
    {
        return Transform.Mul(transform, vertexPos);
    }

    private static Vector2 Corner(Vector2 vertexPos, Transform transform, float radius = 1.3f)
    {
        var cornerPos = Vector2.Subtract(vertexPos, transform.Position);
        cornerPos.Normalize();
        cornerPos *= radius;

        return Vector2.Subtract(vertexPos, cornerPos);
    }
}
