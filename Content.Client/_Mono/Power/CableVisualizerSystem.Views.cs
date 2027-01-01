using Content.Shared.Wires;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;

namespace Content.Client.Power.Visualizers;

public sealed partial class CableVisualizerSystem
{
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SpriteSystem _sprites = default!;

    private sealed class CableView
    {
        public Direction Facing;
        public Dictionary<EntityUid, (string? Prefix, WireVisDirFlags Mask)> Cables = new();
    }

    private Dictionary<EntityUid, CableView> _views = new();
    private Dictionary<(string? Prefix, WireVisDirFlags Mask, Direction Facing), RSI.StateId> _states = new();

    private void InitializeCableViews()
    {
        UpdatesAfter.Add(typeof(SharedEyeSystem));
        UpdatesAfter.Add(typeof(AppearanceSystem));
        SubscribeLocalEvent<CableVisualizerComponent, EntParentChangedMessage>(OnCableParentChanged);
        SubscribeLocalEvent<CableVisualizerComponent, ComponentShutdown>(OnCableShutdown);
    }

    private void OnCableParentChanged(Entity<CableVisualizerComponent> ent, ref EntParentChangedMessage args)
    {
        if (!ent.Comp.ViewRelative)
            return;

        if (args.OldParent is { } oldParent)
            RemoveCable(ent, oldParent);

        if (args.Transform.ParentUid.IsValid() && ent.Comp.Running && TryComp<AppearanceComponent>(ent, out var appearance))
            _appearanceSystem.QueueUpdate(ent, appearance);
    }

    private void OnCableShutdown(Entity<CableVisualizerComponent> ent, ref ComponentShutdown args)
    {
        if (ent.Comp.ViewRelative)
            RemoveCable(ent, Transform(ent).ParentUid);
    }

    private void RemoveCable(EntityUid uid, EntityUid parent)
    {
        if (_views.TryGetValue(parent, out var view) && view.Cables.Remove(uid) && view.Cables.Count == 0)
            _views.Remove(parent);
    }

    private void UpdateCableView(Entity<SpriteComponent> sprite, string? prefix, WireVisDirFlags mask)
    {
        var parent = Transform(sprite).ParentUid;
        if (!parent.IsValid())
            return;

        if (!_views.TryGetValue(parent, out var view))
        {
            view = new CableView { Facing = (_transform.GetWorldRotation(parent) + _eye.CurrentEye.Rotation).GetCardinalDir() };
            _views.Add(parent, view);
        }

        view.Cables[sprite.Owner] = (prefix, mask);
        SetViewState(sprite, prefix, mask, view.Facing);
    }

    public override void FrameUpdate(float frameTime)
    {
        var eye = _eye.CurrentEye.Rotation;
        foreach (var (parent, view) in _views)
        {
            if (!TryComp<TransformComponent>(parent, out var transform))
            {
                _views.Remove(parent);
                continue;
            }

            var facing = (_transform.GetWorldRotation(transform) + eye).GetCardinalDir();
            if (view.Facing == facing)
                continue;

            view.Facing = facing;
            foreach (var (uid, cable) in view.Cables)
            {
                if (TryComp<SpriteComponent>(uid, out var sprite) && sprite.Visible)
                    SetViewState((uid, sprite), cable.Prefix, cable.Mask, facing);
            }
        }
    }

    private void SetViewState(Entity<SpriteComponent> sprite, string? prefix, WireVisDirFlags mask, Direction facing)
    {
        if (!_sprites.TryGetLayer(sprite.AsNullable(), 0, out var layer, true))
            return;

        var key = (prefix, mask, facing);
        if (!_states.TryGetValue(key, out var state))
        {
            for (var turn = facing; turn != Direction.South; turn = turn.GetClockwise90Degrees())
            {
                mask = ((mask & WireVisDirFlags.North) != 0 ? WireVisDirFlags.West : 0)
                     | ((mask & WireVisDirFlags.West) != 0 ? WireVisDirFlags.South : 0)
                     | ((mask & WireVisDirFlags.South) != 0 ? WireVisDirFlags.East : 0)
                     | ((mask & WireVisDirFlags.East) != 0 ? WireVisDirFlags.North : 0);
            }

            state = $"{prefix}{(int) mask}";
            _states.Add(key, state);
        }

        _sprites.LayerSetRsiState(layer, state);
        _sprites.LayerSetRotation(layer, -facing.ToAngle());
    }
}
