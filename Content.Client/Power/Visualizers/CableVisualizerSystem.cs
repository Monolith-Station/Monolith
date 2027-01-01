using Content.Client.SubFloor;
using Content.Shared.Wires;
using Robust.Client.GameObjects;

namespace Content.Client.Power.Visualizers;

public sealed partial class CableVisualizerSystem : EntitySystem
{
    [Dependency] private AppearanceSystem _appearanceSystem = default!;

    public override void Initialize()
    {
        base.Initialize();
        InitializeCableViews(); // Mono

        SubscribeLocalEvent<CableVisualizerComponent, AppearanceChangeEvent>(OnAppearanceChange, after: new[] { typeof(SubFloorHideSystem) });
    }

    private void OnAppearanceChange(EntityUid uid, CableVisualizerComponent component, ref AppearanceChangeEvent args)
    {
        // Mono
        if (args.Sprite is not { Visible: true })
        {
            if (component.ViewRelative && _views.Count != 0)
                RemoveCable(uid, Transform(uid).ParentUid);

            // This entity is probably below a floor and is not even visible to the user -> don't bother updating sprite data.
            // Note that if the subfloor visuals change, then another AppearanceChangeEvent will get triggered.
            return;
        }

        if (!_appearanceSystem.TryGetData<WireVisDirFlags>(uid, WireVisVisuals.ConnectedMask, out var mask, args.Component))
            mask = WireVisDirFlags.None;

        // Mono
        if (component.ViewRelative)
        {
            UpdateCableView((uid, args.Sprite), component.StatePrefix, mask);
            return;
        }

        args.Sprite.LayerSetState(0, $"{component.StatePrefix}{(int) mask}");
    }
}
