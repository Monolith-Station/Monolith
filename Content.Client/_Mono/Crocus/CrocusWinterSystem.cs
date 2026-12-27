using System.Numerics;
using Content.Shared._Mono.Crocus;
using Content.Shared.Buckle;
using Content.Shared.Humanoid;
using Content.Shared.Sprite;
using Content.Shared.Standing;
using Content.Shared.Weather;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Crocus;

public sealed partial class CrocusWinterSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private ITileDefinitionManager _definitions = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;

    private CrocusWinterPrototype _settings = default!;
    private HashSet<int> _snow = new();
    private Dictionary<EntityUid, SnowLayer> _levels = new();
    private Dictionary<EntityUid, Stride> _strides = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<CrocusWinterComponent, ComponentStartup>(OnWinter);
        SubscribeLocalEvent<CrocusWinterComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<RandomSpriteComponent, ComponentStartup>(OnTree);
        SubscribeLocalEvent<HumanoidAppearanceComponent, MoveEvent>(OnMove);
        SubscribeLocalEvent<HumanoidAppearanceComponent, ComponentShutdown>(OnOwnerShutdown);
    }

    private void OnWinter(Entity<CrocusWinterComponent> ent, ref ComponentStartup args)
    {
        if (_levels.Count == 0)
        {
            _settings = _prototypes.Index(CrocusWinterPrototype.Settings);
            _snow.Clear();
            foreach (var tile in _settings.SnowTiles.Values)
                _snow.Add(_definitions[tile.Id].TileId);
            _overlays.AddOverlay(new SnowOverlay(this));
        }

        _levels[ent.Owner] = new SnowLayer();
    }

    private void OnShutdown(Entity<CrocusWinterComponent> ent, ref ComponentShutdown args)
    {
        if (!_levels.Remove(ent.Owner) || _levels.Count > 0)
            return;

        _overlays.RemoveOverlay<SnowOverlay>();
        _strides.Clear();
    }

    private void OnTree(Entity<RandomSpriteComponent> ent, ref ComponentStartup args)
    {
        if (_levels.Count == 0 || _settings.SnowyPines.Length == 0 || MetaData(ent.Owner).EntityPrototype is not { } prototype ||
            !_settings.Pines.Contains(prototype.ID) || Transform(ent.Owner).MapUid is not { } map ||
            !_levels.ContainsKey(map) || !TryComp<SpriteComponent>(ent.Owner, out var sprite))
            return;

        Entity<SpriteComponent?> tree = (ent.Owner, sprite);
        var pines = _settings.SnowyPines;
        var index = (int) ((uint) GetNetEntity(ent.Owner).Id % pines.Length);
        var layer = _sprites.LayerMapReserve(tree, "crocusSnow");
        _sprites.LayerSetSprite(tree, layer, pines[index]);
        _sprites.LayerSetOffset(tree, layer, _settings.PineOffset);
        _sprites.LayerSetVisible(tree, layer, true);
        _sprites.LayerSetVisible(tree, "random", false);
    }

    private void OnOwnerShutdown(Entity<HumanoidAppearanceComponent> ent, ref ComponentShutdown args)
    {
        _strides.Remove(ent.Owner);
    }

    private void OnMove(Entity<HumanoidAppearanceComponent> ent, ref MoveEvent args)
    {
        if (_levels.Count == 0 || !_timing.ApplyingState || _settings.StepDistance <= 0 ||
            _settings.MaxFootprints <= 0 || _settings.FootprintLifetime <= 0)
            return;

        var map = args.NewPosition.EntityId;
        if (args.ParentChanged || !_levels.TryGetValue(map, out var level))
        {
            _strides.Remove(ent.Owner);
            return;
        }

        if (!_strides.TryGetValue(ent.Owner, out var stride))
        {
            stride = new Stride(args.OldPosition.Position, _settings.FootOffset);
            _strides.Add(ent.Owner, stride);
        }

        var delta = args.NewPosition.Position - stride.Position;
        if (delta == Vector2.Zero)
            return;

        stride.Position = args.NewPosition.Position;
        var distance = delta.Length();
        if (!float.IsFinite(distance) || distance > _settings.StepDistance)
        {
            stride.Distance = 0;
            return;
        }

        stride.Distance += distance;
        if (stride.Distance < _settings.StepDistance)
            return;

        stride.Distance -= _settings.StepDistance;
        var rotation = delta.ToWorldAngle();
        var foot = args.NewPosition.Offset(rotation.RotateVec(new Vector2(stride.Offset, 0)));
        if (!TryComp<MapGridComponent>(map, out var grid) ||
            !_maps.TryGetTileRef(map, grid, foot, out var tile) || !_snow.Contains(tile.Tile.TypeId) ||
            !TryComp<PhysicsComponent>(ent.Owner, out var body) || body.BodyStatus != BodyStatus.OnGround ||
            _standing.IsDown(ent.Owner) || _buckle.IsBuckled(ent.Owner))
            return;

        stride.Offset = -stride.Offset;
        if (level.Prints.Count >= _settings.MaxFootprints)
            level.Prints.Dequeue();
        level.Prints.Enqueue(new Print(foot.Position, rotation, level.Clock + _settings.FootprintLifetime));
    }

    public override void FrameUpdate(float frameTime)
    {
        foreach (var (map, level) in _levels)
        {
            if (level.Prints.Count == 0)
                continue;

            var rate = 1f;
            if (TryComp<WeatherComponent>(map, out var weather))
            {
                foreach (var id in weather.Weather.Keys)
                {
                    if (_settings.SnowfallRates.TryGetValue(id, out var multiplier))
                        rate = MathF.Max(rate, multiplier);
                }
            }

            level.Clock += frameTime * rate;
            while (level.Prints.TryPeek(out var print) && print.Expires <= level.Clock)
                level.Prints.Dequeue();
        }
    }

    private void Draw(in OverlayDrawArgs args)
    {
        if (!_levels.TryGetValue(args.MapUid, out var level) || level.Prints.Count == 0)
            return;

        var texture = _sprites.Frame0(_settings.Footprint);
        var center = (Vector2) texture.Size / (2 * EyeManager.PixelsPerMeter);
        var color = _settings.FootprintColor;
        foreach (var print in level.Prints)
        {
            if (!args.WorldAABB.Contains(print.Position))
                continue;

            var remaining = (float) (print.Expires - level.Clock) / _settings.FootprintLifetime;
            args.WorldHandle.DrawTexture(texture, print.Position - center, print.Rotation, color.WithAlpha(color.A * remaining));
        }
    }

    private sealed class Stride(Vector2 position, float offset)
    {
        public Vector2 Position = position;
        public float Offset = offset;
        public float Distance;
    }

    private sealed class SnowLayer
    {
        public Queue<Print> Prints = new();
        public double Clock;
    }

    private record struct Print(Vector2 Position, Angle Rotation, double Expires);

    private sealed class SnowOverlay(CrocusWinterSystem system) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowEntities;
        protected override void Draw(in OverlayDrawArgs args) => system.Draw(args);
    }
}
