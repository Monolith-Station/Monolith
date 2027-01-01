using Content.Client.Atmos.EntitySystems;
using Content.Client.SubFloor;
using Content.Shared._Mono.Plumbing;
using Content.Shared.Atmos;
using Content.Shared.Hands.Components;
using Content.Shared.RCD.Systems;
using Robust.Client.GameObjects;
using Robust.Client.Player;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Plumbing;

public sealed partial class PlumbingConnectorSystem : EntitySystem
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;

    private HashSet<Entity<PlumbingConnectorComponent>> _revealed = new();
    private HashSet<Entity<PlumbingConnectorComponent>> _nearby = new();
    private TimeSpan _nextScan;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlumbingConnectorComponent, AppearanceChangeEvent>(OnAppearance, after: [typeof(SubFloorHideSystem)]);
        SubscribeLocalEvent<PlumbingConnectorComponent, MoveEvent>(OnMove);
        SubscribeLocalEvent<PlumbingConnectorComponent, AnchorStateChangedEvent>(OnAnchor);
    }

    public override void Update(float frameTime)
    {
        if (!_timing.IsFirstTimePredicted)
            return;

        var player = _player.LocalEntity;
        if (TryComp<HandsComponent>(player, out var hands) && TryComp<RpldComponent>(hands.ActiveHand?.HeldEntity, out var tool))
        {
            if (_timing.CurTime < _nextScan)
                return;

            _nextScan = _timing.CurTime + TimeSpan.FromMilliseconds(100);
            var origin = Transform(player.Value).Coordinates;
            _lookup.GetEntitiesInRange(origin, tool.RevealRange, _nearby, TrayScannerSystem.Flags);
            foreach (var ent in _nearby)
            {
                if (ent.Comp.Duct == PipeDirection.None && !_transform.InRange(origin, Transform(ent).Coordinates, tool.RevealRange))
                    _nearby.Remove(ent);
            }
        }
        else if (_revealed.Count == 0)
            return;

        foreach (var ent in _revealed)
        {
            if (!_nearby.Contains(ent) && TryComp<AppearanceComponent>(ent, out var appearance))
                _appearance.QueueUpdate(ent, appearance);
        }

        foreach (var ent in _nearby)
        {
            if (!_revealed.Contains(ent) && TryComp<AppearanceComponent>(ent, out var appearance))
                _appearance.QueueUpdate(ent, appearance);
        }

        (_revealed, _nearby) = (_nearby, _revealed);
        _nearby.Clear();
    }

    private void OnAnchor(Entity<PlumbingConnectorComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (TryComp<AppearanceComponent>(ent, out var appearance))
            _appearance.QueueUpdate(ent, appearance);
    }

    private void OnMove(Entity<PlumbingConnectorComponent> ent, ref MoveEvent args)
    {
        if (args.Component.Anchored && args.OldRotation != args.NewRotation && TryComp<AppearanceComponent>(ent, out var appearance))
            _appearance.QueueUpdate(ent, appearance);
    }

    private void OnAppearance(Entity<PlumbingConnectorComponent> ent, ref AppearanceChangeEvent args)
    {
        var xform = Transform(ent);
        if (args.Sprite == null || xform.MapID == MapId.Nullspace)
            return;

        Entity<SpriteComponent> sprite = (ent.Owner, args.Sprite);
        var revealed = xform.Anchored && _revealed.Contains(ent);
        var duct = ent.Comp.Duct != PipeDirection.None;
        if (duct && revealed && !args.Sprite.Visible)
        {
            _sprites.SetVisible(sprite.AsNullable(), true);
            _sprites.LayerSetVisible(sprite.AsNullable(), PipeVisualLayers.Pipe, true);
        }

        if (!args.Sprite.Visible)
            return;

        var visible = revealed || duct && xform.Anchored;
        _appearance.TryGetData<PipeDirection>(ent, PlumbingVisuals.Connections, out var connected, args.Component);
        UpdatePorts(sprite, ent.Comp, connected.RotatePipeDirection(-xform.LocalRotation), visible);
    }

    public PipeDirection PreviewConnections(MapGridData grid, PipeDirection directions, Angle rotation)
    {
        var connected = PipeDirection.None;
        for (var i = 0; i < PipeDirectionHelpers.PipeDirections; i++)
        {
            var local = (PipeDirection) (1 << i);
            if (!directions.HasDirection(local))
                continue;

            var dir = local.RotatePipeDirection(rotation);
            foreach (var uid in _map.GetAnchoredEntities(grid.GridUid, grid.Component, grid.Position.Offset(dir.ToDirection())))
            {
                if (!TryComp<PlumbingConnectorComponent>(uid, out var other) ||
                    !other.Directions.RotatePipeDirection(Transform(uid).LocalRotation).HasDirection(dir.GetOpposite()))
                    continue;

                connected |= local;
                break;
            }
        }

        return connected;
    }

    private void UpdatePorts(Entity<SpriteComponent> sprite, PlumbingConnectorComponent connector,
        PipeDirection connected, bool visible)
    {
        var ent = sprite.AsNullable();
        if (_sprites.TryGetLayer(ent, PlumbingVisualLayers.Manifold, out var manifold, false))
            _sprites.LayerSetVisible(manifold, visible);

        for (var i = 0; i < PipeDirectionHelpers.PipeDirections; i++)
        {
            var dir = (PipeDirection) (1 << i);
            if (!connector.Directions.HasDirection(dir))
                continue;

            if (!_sprites.TryGetLayer(ent, dir, out var layer, false))
            {
                if (!visible)
                    continue;

                layer = sprite.Comp.LayerData[_sprites.LayerMapReserve(ent, dir)];
                _sprites.LayerSetRenderingStrategy(layer, LayerRenderingStrategy.Default);
                _sprites.LayerSetRotation(layer, dir.ToAngle());
                _sprites.LayerSetColor(layer, connector.Mixing.HasDirection(dir) ? connector.MixingColor :
                    connector.Inlets.HasDirection(dir) ? connector.InletColor : connector.OutletColor);
            }

            _sprites.LayerSetVisible(layer, visible);
            if (!visible)
                continue;

            var linked = connected.HasDirection(dir);
            var outlet = connector.Outlets.HasDirection(dir);
            var open = outlet ? connector.OutletDisconnected : connector.Disconnected;
            var joined = outlet ? connector.OutletConnected : connector.Connected;
            var spec = linked ? joined : open;
            if (layer.RSI != null && open.RsiPath == joined.RsiPath)
                _sprites.LayerSetRsiState(layer, spec.RsiState);
            else
                _sprites.LayerSetRsi(layer, spec.RsiPath, spec.RsiState);
        }
    }

    public void UpdatePreview(Entity<SpriteComponent> sprite, PlumbingConnectorComponent connector,
        PipeDirection? connections, RpldComponent? preview)
    {
        var connected = connections.GetValueOrDefault();
        UpdatePorts(sprite, connector, connected, connections.HasValue);

        var ent = sprite.AsNullable();
        for (var i = 0; i < PipeDirectionHelpers.PipeDirections; i++)
        {
            var dir = (PipeDirection) (1 << i);
            if (!connector.Directions.HasDirection(dir))
                continue;

            var linked = connected.HasDirection(dir);
            var side = dir.ToDirection();
            if (!_sprites.TryGetLayer(ent, side, out var link, false))
            {
                if (!linked || preview == null)
                    continue;

                link = sprite.Comp.LayerData[_sprites.LayerMapReserve(ent, side)];
                _sprites.LayerSetRsi(link, preview.Link.RsiPath, preview.Link.RsiState);
                _sprites.LayerSetOffset(link, side.ToVec() * 0.5f);
                _sprites.LayerSetRotation(link, side.ToAngle());
            }

            _sprites.LayerSetVisible(link, linked);
        }
    }
}
