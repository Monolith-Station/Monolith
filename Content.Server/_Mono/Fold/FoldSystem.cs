using Content.Server.Atmos.EntitySystems;
using Content.Shared._Mono.Fold;
using Content.Shared.Atmos;
using Robust.Server.GameObjects;
using Robust.Server.GameStates;
using Robust.Shared.Player;

namespace Content.Server._Mono.Fold;

public sealed partial class FoldSystem : SharedFoldSystem
{
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private PvsOverrideSystem _pvs = default!;
    [Dependency] private ViewSubscriberSystem _views = default!;
    private readonly HashSet<(EntityUid Wall, ICommonSession Session)> _subscribed = new();
    private readonly HashSet<(EntityUid Wall, ICommonSession Session)> _wanted = new();
    private TimeSpan _next;
    private float _airTime;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<FoldSurfaceComponent, ComponentStartup>((uid, _, _) =>
        {
            _pvs.AddGlobalOverride(uid);
            _next = TimeSpan.Zero;
        });
        SubscribeLocalEvent<FoldSurfaceComponent, ComponentShutdown>((uid, _, _) =>
        {
            _pvs.RemoveGlobalOverride(uid);
            _next = TimeSpan.Zero;
        });
    }

    private void ExchangeAir(Face first, Face second)
    {
        if (Air(first) is not { } a || Air(second) is not { } b ||
            ReferenceEquals(a, b) || a.Immutable && b.Immutable ||
            _atmos.CompareExchange(a, b) == AtmosphereSystem.GasCompareResult.NoExchange)
            return;

        // One open edge in a four-neighbour tile.
        var fromA = a.RemoveRatio(0.2f);
        var fromB = b.RemoveRatio(0.2f);
        _atmos.Merge(a, fromB);
        _atmos.Merge(b, fromA);
        if (!a.Immutable)
            Air(first, true);
        if (!b.Immutable)
            Air(second, true);
    }

    private GasMixture? Air(Face face, bool excite = false)
    {
        var wall = Transform(face.Wall);
        if (wall.GridUid is not { } grid || !_atmos.IsSimulatedGrid(grid))
            return null;

        var direction = face.Normal.GetDir().ToAtmosDirection();
        var tile = Xforms.GetGridTilePositionOrDefault((face.Wall, wall)).Offset(direction);
        if (_atmos.IsTileAirBlocked(grid, tile, direction.GetOpposite()))
            return null;

        return _atmos.GetTileMixture(grid, wall.MapUid, tile, excite);
    }

    protected override void Beam(EntityUid user, FoldTraceEvent trace)
    {
        RaiseNetworkEvent(trace, Filter.Pvs(user).RemovePlayerByAttachedEntity(user));
    }

    public override void Update(float frameTime)
    {
        _airTime += frameTime;
        var exchange = _atmos.AtmosTickRate > 0 && _airTime >= _atmos.AtmosTime;
        if (!exchange && Timing.CurTime < _next)
            return;

        Collect();
        if (exchange)
        {
            _airTime %= _atmos.AtmosTime;
            foreach (var face in Faces)
            {
                if (!face.Second && Partner(face, out var other))
                    ExchangeAir(face, other);
            }
        }

        if (Timing.CurTime < _next)
            return;
        _next = Timing.CurTime + TimeSpan.FromMilliseconds(100);
        _wanted.Clear();
        foreach (var face in Faces)
        {
            if (!Partner(face, out var other))
                continue;

            var mouth = GetMouth(face);
            var viewers = EntityQueryEnumerator<ActorComponent>();
            while (viewers.MoveNext(out var uid, out var actor))
            {
                var viewer = Xforms.GetMapCoordinates(uid);
                if (viewer.MapId != mouth.Center.MapId)
                    continue;

                var range = _subscribed.Contains((other.Wall, actor.PlayerSession)) ? 22f : 18f;
                if ((viewer.Position - mouth.Center.Position).LengthSquared() > range * range)
                    continue;

                _wanted.Add((face.Wall, actor.PlayerSession));
                _wanted.Add((other.Wall, actor.PlayerSession));
            }
        }

        foreach (var view in _subscribed)
        {
            if (!_wanted.Contains(view))
                _views.RemoveViewSubscriber(view.Wall, view.Session);
        }
        foreach (var view in _wanted)
        {
            if (!_subscribed.Contains(view))
                _views.AddViewSubscriber(view.Wall, view.Session);
        }
        _subscribed.Clear();
        _subscribed.UnionWith(_wanted);
    }
}
