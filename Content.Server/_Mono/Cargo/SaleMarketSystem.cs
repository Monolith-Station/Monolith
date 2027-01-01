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
    private HashSet<ProtoId<StackPrototype>> _printableStacks = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _market = new());
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(args =>
        {
            if (args.WasModified<LatheRecipePrototype>() || args.WasModified<EntityPrototype>())
                _printable = null;
        });
    }

    internal void Classify(ref SaleLoad load, EntityUid item, double value)
    {
        if (value <= 0)
            return;
        if (HasComp<MaterialComponent>(item))
        {
            load.Materials += value;
            return;
        }

        if (_printable == null)
        {
            _printable = new();
            _printableStacks.Clear();
            foreach (var recipe in _prototypes.EnumeratePrototypes<LatheRecipePrototype>())
            {
                if (recipe.Result is not { } result || !_printable.Add(result.Id))
                    continue;
                if (_prototypes.TryIndex(result, out var product) &&
                    product.TryComp<StackComponent>(out var stack, Factory))
                    _printableStacks.Add(stack.StackTypeId);
            }
        }

        if (TryComp<StackComponent>(item, out var stackable))
        {
            if (_printableStacks.Contains(stackable.StackTypeId))
                load.AddPrintable(value, stackable.Count);
            return;
        }

        if (MetaData(item).EntityPrototype is { } prototype && _printable.Contains(prototype.ID))
            load.AddPrintable(value, 1);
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
