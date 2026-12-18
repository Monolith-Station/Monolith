using Content.Shared._Mono.Grid;
using Robust.Client.Graphics;

namespace Content.Client._Mono.Grid;

public sealed partial class GridImpactEffectsSystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;

    private GridImpactOverlay _overlay = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlay = new GridImpactOverlay();
        _overlays.AddOverlay(_overlay);
        SubscribeNetworkEvent<GridImpactEvent>(OnImpact);
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay<GridImpactOverlay>();
        _overlay.Dispose();
        base.Shutdown();
    }

    private void OnImpact(GridImpactEvent ev)
    {
        if (TryGetEntity(ev.Grid, out var grid))
            _overlay.Add(grid.Value, ev);
    }
}
