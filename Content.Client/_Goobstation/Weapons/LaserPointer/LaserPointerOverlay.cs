// Mono Start
using Content.Client._Scp.Shaders.Bloom;
using Content.Shared.Chemistry.Components;
// Mono End
using Content.Shared._Goobstation.Weapons.SmartGun;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using DrawDepth = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Client._Goobstation.Weapons.LaserPointer;

public sealed partial class LaserPointerOverlay : Overlay // Mono
{
    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;
    private readonly IEntityManager _entManager;

    private readonly TransformSystem _transform;

    private readonly ShaderInstance _unshadedShader;

    public LaserPointerOverlay(IEntityManager entManager, IPrototypeManager prototype)
    {
        ZIndex = (int) DrawDepth.Effects;

        _entManager = entManager;

        _transform = entManager.System<TransformSystem>();

        // Mono Start
        _unshadedShader = prototype.Index(Unshaded).Instance();
        _beamShader = prototype.Index(Beam).Instance();
        _light = entManager.System<SpriteSystem>().Frame0(BloomOverlayVisualsComponent.Point);
        _maps = entManager.System<SharedMapSystem>();
        _smoke = entManager.GetEntityQuery<SmokeComponent>();
        _occluders = entManager.GetEntityQuery<OccluderComponent>();
        // Mono End
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        // Mono Start
        var pixel = (args.Viewport.Eye?.Zoom.X ?? 1f) / (args.Viewport.RenderScale.X * EyeManager.PixelsPerMeter);
        var bounds = args.WorldAABB.Enlarged(12f * pixel);
        _glows.Clear();
        // Mono End
        var currentMapId = args.MapId;

        var xformQuery = _entManager.GetEntityQuery<TransformComponent>();
        var query = _entManager.EntityQueryEnumerator<LaserPointerManagerComponent>();
        handle.UseShader(_beamShader); // Mono
        while (query.MoveNext(out var manager))
        {
            foreach (var (netEnt, data) in manager.Data)
            {
                var ent = _entManager.GetEntity(netEnt);

                if (!_entManager.EntityExists(ent) || !xformQuery.TryComp(ent, out var xform))
                    continue;

                if (xform.MapID != currentMapId)
                    continue;

                var start = data.Start;
                var end = data.End;

                var coords = _transform.GetMapCoordinates(ent, xform);
                if (coords.MapId != MapId.Nullspace && coords.MapId == currentMapId)
                    start = coords.Position;

                var (left, right) = MinMax(start.X, end.X);
                var (bottom, top) = MinMax(start.Y, end.Y);

                if (!bounds.Intersects(new Box2(left, bottom, right, top)))
                    continue;

                DrawSight(handle, xform.GridUid, start, end, data.Color, pixel); // Mono
            }
        }

        DrawGlows(handle); // Mono
        handle.UseShader(null);
    }

    private static (float min, float max) MinMax(float a, float b)
    {
        return a >= b ? (b, a) : (a, b);
    }
}
