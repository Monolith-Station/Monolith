using Content.Server.Station.Systems;
using Content.Shared.GameTicking;
using Content.Shared.Materials;
using Content.Shared.Research.Prototypes;
using Content.Shared.Stacks;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Cargo;

public sealed partial class SaleMarketSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private StationSystem _stations = default!;

    private static ProtoId<SaleMarketPrototype> Rates = "StationSales";
    private SaleMarket _market = new();
    private HashSet<string>? _printable;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _market = new());
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(args =>
        {
            if (args.WasModified<LatheRecipePrototype>())
                _printable = null;
        });
    }

    internal SaleLoad Classify(EntityUid item, double value)
    {
        if (value <= 0)
            return default;
        if (HasComp<MaterialComponent>(item))
            return new SaleLoad { Materials = value };

        if (_printable == null)
        {
            _printable = new();
            foreach (var recipe in _prototypes.EnumeratePrototypes<LatheRecipePrototype>())
            {
                if (recipe.Result is { } result)
                    _printable.Add(result.Id);
            }
        }

        if (MetaData(item).EntityPrototype is not { } prototype || !_printable.Contains(prototype.ID))
            return default;

        return new SaleLoad
        {
            PrintableValue = value,
            PrintableUnits = TryComp<StackComponent>(item, out var stack) ? stack.Count : 1,
        };
    }

    internal static byte Discount(double gross, int payout)
    {
        var whole = Math.Floor(gross);
        return whole > payout && payout > 0 ? (byte)(100 * (whole - payout) / whole) : (byte)0;
    }

    internal int Price(EntityUid grid, EntityUid actor, double gross, SaleLoad load = default, bool commit = false)
    {
        return (int) Appraise(grid, actor, gross, load, commit);
    }

    internal double Appraise(EntityUid grid, EntityUid actor, double gross, SaleLoad load, bool commit = false)
    {
        if (!TryComp<ActorComponent>(actor, out var player) || player.PlayerSession.AttachedEntity != actor)
            return 0;

        return _market.Price(_prototypes.Index(Rates).Rates, _stations.GetOwningStation(grid) ?? grid,
            player.PlayerSession.UserId, _timing.CurTime, gross, load, commit);
    }
}
