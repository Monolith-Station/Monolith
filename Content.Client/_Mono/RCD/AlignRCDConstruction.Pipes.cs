using Content.Client.Atmos;
using Content.Shared._Mono.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.RCD.Components;
using Robust.Client.Graphics;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Client.RCD;

public sealed partial class AlignRCDConstruction
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    private AtmosPipeLayer? _previewLayer;
    private bool _drawGuides;

    private void UpdatePipePreview(EntityUid grid, MapGridComponent mapGrid)
    {
        _drawGuides = false;
        if (!_entityManager.TryGetComponent<RCDComponent>(pManager.CurrentPermission?.MobUid, out var tool) || !tool.IsRpd)
            return;

        var layer = tool.PipeLayer;
        if (layer == null)
        {
            var center = _mapSystem.GridTileToLocal(grid, mapGrid, CurrentTile.GridIndices);
            var cursor = _transformSystem.WithEntityId(_unalignedMouseCoords, grid);
            layer = PipeLayerPlacement.FromCursor(cursor.Position - center.Position);
        }

        if (_previewLayer != layer)
        {
            if (!_rcdSystem.TryGetPipePrototype(tool, layer.Value, out var id))
                return;

            _previewLayer = layer;
            PipePlacementPreview.SetSprite(pManager, _entityManager, _prototypes.Index(id));
        }

        _drawGuides = tool.PipeLayer == null;
    }

    public override void Render(in OverlayDrawArgs args)
    {
        if (_drawGuides && _transformSystem.GetGrid(MouseCoords) is { } grid)
        {
            var center = _transformSystem.ToMapCoordinates(MouseCoords).Position;
            PipePlacementPreview.DrawGuides(args, center, _transformSystem.GetWorldRotation(grid));
        }

        base.Render(args);
    }
}
