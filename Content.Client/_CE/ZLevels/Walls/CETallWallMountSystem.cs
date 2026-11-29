using System.Numerics;
using Content.Shared._CE.ZLevels.Core.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Map.Components;
using DrawDepthTag = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Client._CE.ZLevels.Walls;

/// <summary>
/// Show wallmounts correctly on taller walls.
/// </summary>
public sealed partial class CETallWallMountSystem : EntitySystem
{
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private static readonly Vector2i[] Steps = [Vector2i.Zero, Vector2i.Up, Vector2i.Down, Vector2i.Left, Vector2i.Right];

    private readonly Dictionary<string, bool> _wallMountPrototypes = new();

    public override void FrameUpdate(float frameTime)
    {
        var eyeRotation = _eye.CurrentEye.Rotation;
        var walls = EntityQueryEnumerator<CETallWallComponent, TransformComponent>();
        while (walls.MoveNext(out var wall, out _, out var xform))
        {
            if (!xform.Anchored || xform.GridUid is not { } gridUid || !TryComp<MapGridComponent>(gridUid, out var grid))
                continue;

            var wallTile = _map.TileIndicesFor(gridUid, grid, xform.Coordinates);
            foreach (var step in Steps)
            {
                var tile = wallTile + step;
                var anchored = _map.GetAnchoredEntities(gridUid, grid, tile);
                while (anchored.MoveNext(out var ent))
                {
                    if (ent == wall || !IsWallMount(ent.Value) || !TryComp<SpriteComponent>(ent, out var sprite))
                        continue;

                    var mountXform = Transform(ent.Value);
                    var reach = mountXform.LocalRotation.RotateVec(sprite.Offset);
                    if (tile + new Vector2i((int)MathF.Round(reach.X), (int)MathF.Round(reach.Y)) != wallTile)
                        continue;

                    var facing = (_transform.GetWorldRotation(mountXform) + eyeRotation).RotateVec(-Vector2.UnitY);
                    var depth = (int)(facing.Y < -0.5f ? DrawDepthTag.OverMobs : DrawDepthTag.WallMountedItems);
                    if (sprite.DrawDepth != depth)
                        _sprite.SetDrawDepth((ent.Value, sprite), depth);
                }
            }
        }
    }

    private bool IsWallMount(EntityUid uid)
    {
        if (MetaData(uid).EntityPrototype is not { } proto)
            return false;

        if (!_wallMountPrototypes.TryGetValue(proto.ID, out var mount))
        {
            mount = proto.TryComp<SpriteComponent>(out var sprite, EntityManager.ComponentFactory) &&
                    sprite.DrawDepth == (int) DrawDepthTag.WallMountedItems;
            _wallMountPrototypes[proto.ID] = mount;
        }

        return mount;
    }
}
