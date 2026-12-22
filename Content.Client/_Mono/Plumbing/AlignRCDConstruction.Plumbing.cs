using Content.Client._Mono.Plumbing;
using Content.Shared._Mono.Plumbing;
using Content.Shared.Atmos;
using Content.Shared.RCD.Systems;
using Robust.Client.GameObjects;

namespace Content.Client.RCD;

public sealed partial class AlignRCDConstruction
{
    private PlumbingConnectorSystem? _plumbing;
    private PipeDirection? _previewConnections;

    private void UpdatePlumbingPreview(RpldComponent? tool, MapGridData? grid)
    {
        var ghost = pManager.CurrentPlacementOverlayEntity;
        if (!_entityManager.TryGetComponent<PlumbingConnectorComponent>(ghost, out var connector) ||
            !_entityManager.TryGetComponent<SpriteComponent>(ghost, out var sprite))
            return;

        _plumbing ??= _entityManager.System<PlumbingConnectorSystem>();
        PipeDirection? connected = connector.Duct == PipeDirection.None ? null : PipeDirection.None;
        if (tool != null && grid is { } target)
        {
            ValidPlaceColor = tool.PreviewColor;
            connected = _plumbing.PreviewConnections(target, connector.Directions, pManager.Direction.ToAngle());
        }

        if (connected == _previewConnections)
            return;

        _previewConnections = connected;
        _plumbing.UpdatePreview((ghost.Value, sprite), connector, connected, tool);
    }
}
