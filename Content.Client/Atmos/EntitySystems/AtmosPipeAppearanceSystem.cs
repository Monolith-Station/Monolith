using Content.Client.SubFloor;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Content.Shared.Atmos.Piping;
using JetBrains.Annotations;
using Robust.Client.GameObjects;

namespace Content.Client.Atmos.EntitySystems;

[UsedImplicitly]
public sealed partial class AtmosPipeAppearanceSystem : SharedAtmosPipeAppearanceSystem
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SpriteSystem _sprite = default!;

    // Mono Start
    private PipeConnectionLayer[] _directions = Enum.GetValues<PipeConnectionLayer>();
    private string[,] _keys = new string[PipeDirectionHelpers.PipeDirections, (int)AtmosPipeLayer.Quinary + 1];
    // Mono End

    public override void Initialize()
    {
        base.Initialize();

        // Mono
        for (var d = 0; d < _directions.Length; d++)
        for (var i = 0; i < _keys.GetLength(1); i++)
            _keys[d, i] = _directions[d].ToString() + i;

        SubscribeLocalEvent<PipeAppearanceComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<PipeAppearanceComponent, AppearanceChangeEvent>(OnAppearanceChanged, after: [typeof(SubFloorHideSystem)]);
    }

    private void OnInit(EntityUid uid, PipeAppearanceComponent component, ComponentInit args)
    {
        if (!TryComp(uid, out SpriteComponent? sprite))
            return;

        // Mono
        var count = GetConnectorSlots(uid, out var first);
        for (var d = 0; d < _directions.Length; d++)
        for (var slot = 0; slot < count; slot++)
        {
            var layer = _sprite.LayerMapReserve((uid, sprite), _keys[d, slot]);
            var spec = component.Sprite[first + slot];
            _sprite.LayerSetRsi((uid, sprite), layer, spec.RsiPath, spec.RsiState);
            _sprite.LayerSetDirOffset((uid, sprite), layer, ToOffset(_directions[d]));
        }
    }

    // Mono
    private int GetConnectorSlots(EntityUid uid, out int first)
    {
        var count = GetNumberOfPipeLayers(uid, out var layers);
        first = 0;
        if (layers == null || layers.PipeLayersLocked)
            return count;

        first = (int)layers.CurrentPipeLayer;
        return 1;
    }

    private void OnAppearanceChanged(EntityUid uid, PipeAppearanceComponent component, ref AppearanceChangeEvent args)
    {
        if (args.Sprite == null)
            return;

        if (!args.Sprite.Visible)
        {
            // This entity is probably below a floor and is not even visible to the user -> don't bother updating sprite data.
            // Note that if the subfloor visuals change, then another AppearanceChangeEvent will get triggered.
            return;
        }

        // Mono
        var count = GetConnectorSlots(uid, out var first);
        _appearance.TryGetData<int>(uid, PipeVisuals.VisualState, out var worldConnectedDirections, args.Component);

        if (!_appearance.TryGetData<Color>(uid, PipeColorVisuals.Color, out var color, args.Component))
            color = Color.White;

        // Mono
        for (var slot = 0; slot < count; slot++)
        {
            var i = first + slot;
            // Extract the cardinal pipe orientations for the current pipe layer
            // '15' is the four bit mask that is used to extract the pipe orientations of interest from 'worldConnectedDirections'
            // Fun fact: a collection of four bits is called a 'nibble'! They aren't natively supported :(
            var pipeLayerConnectedDirections = (PipeDirection)(15 & (worldConnectedDirections >> (PipeDirectionHelpers.PipeDirections * i)));

            // Transform the connected directions to local-coordinates
            var connectedDirections = pipeLayerConnectedDirections.RotatePipeDirection(-Transform(uid).LocalRotation);

            for (var d = 0; d < _directions.Length; d++)
            {
                if (!_sprite.LayerMapTryGet((uid, args.Sprite), _keys[d, slot], out var key, false))
                    continue;

                var layer = args.Sprite[key];
                var dir = (PipeDirection)_directions[d];
                var visible = connectedDirections.HasDirection(dir);

                layer.Visible &= visible;

                if (!visible)
                    continue;

                var spec = component.Sprite[i];
                if (layer.ActualRsi?.Path != spec.RsiPath)
                    _sprite.LayerSetRsi((uid, args.Sprite), key, spec.RsiPath, spec.RsiState);

                layer.Color = color;
            }
        }
    }

    private SpriteComponent.DirectionOffset ToOffset(PipeConnectionLayer layer)
    {
        return layer switch
        {
            PipeConnectionLayer.NorthConnection => SpriteComponent.DirectionOffset.Flip,
            PipeConnectionLayer.EastConnection => SpriteComponent.DirectionOffset.CounterClockwise,
            PipeConnectionLayer.WestConnection => SpriteComponent.DirectionOffset.Clockwise,
            _ => SpriteComponent.DirectionOffset.None,
        };
    }

    private enum PipeConnectionLayer : byte
    {
        NorthConnection = PipeDirection.North,
        SouthConnection = PipeDirection.South,
        EastConnection = PipeDirection.East,
        WestConnection = PipeDirection.West,
    }
}
