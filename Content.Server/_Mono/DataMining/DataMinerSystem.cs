using Content.Server._Mono.Store;
using Content.Server.Explosion.EntitySystems;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Radio.EntitySystems;
using Content.Shared.Examine;
using Content.Shared.Power.Components;

namespace Content.Server._Mono.DataMining;

public sealed partial class DataMinerSystem : EntitySystem
{
    [Dependency] private BatterySystem _battery = default!;
    [Dependency] private CurrencyInjectionSystem _currency = default!;
    [Dependency] private ExplosionSystem _explosion = default!;
    [Dependency] private RadioSystem _radio = default!;
    [Dependency] private TriggerSystem _trigger = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DataMinerComponent, AnchorStateChangedEvent>(OnAnchorChanged);
        SubscribeLocalEvent<DataMinerComponent, ExaminedEvent>(OnExamine);
    }

    private void OnAnchorChanged(Entity<DataMinerComponent> ent, ref AnchorStateChangedEvent args)
    {
        ent.Comp.MiningGrid = null;
        ent.Comp.Progress = TimeSpan.Zero;
        if (!args.Anchored || args.Transform.GridUid is not { } grid)
            return;

        var query = EntityQueryEnumerator<DataMinerComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var transform))
        {
            if (uid != ent.Owner && transform.Anchored && transform.GridUid == grid)
                return;
        }

        ent.Comp.MiningGrid = grid;
    }

    private void OnExamine(Entity<DataMinerComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || !TryComp<PowerConsumerComponent>(ent, out var consumer))
            return;

        args.PushMarkup(Loc.GetString("pdv-data-miner-drain", ("amount", (int)consumer.ReceivedPower / 1000)));
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<DataMinerComponent, PowerConsumerComponent, BatteryComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var miner, out var consumer, out var battery, out var transform))
        {
            if (!transform.Anchored || transform.GridUid is not { } grid || consumer.ReceivedPower <= 0)
                continue;

            _battery.ChangeCharge(uid, consumer.ReceivedPower * frameTime, battery);
            var mining = miner.MiningGrid == grid && consumer.ReceivedPower >= miner.MinimumPower &&
                         HasComp<DataMiningGridComponent>(grid);
            if (battery.CurrentCharge >= battery.MaxCharge)
            {
                if (mining)
                {
                    Inject(uid, miner, grid, battery, full: true);
                    _trigger.Trigger(uid);
                }

                _explosion.TriggerExplosive(uid);
                continue;
            }

            if (!mining)
                continue;

            miner.Progress += TimeSpan.FromSeconds(frameTime);
            if (miner.Progress < miner.Interval)
                continue;

            miner.Progress -= miner.Interval;
            Inject(uid, miner, grid, battery, full: false);
        }
    }

    private void Inject(EntityUid uid, DataMinerComponent miner, EntityUid grid, BatteryComponent battery, bool full)
    {
        _currency.InjectCurrency(full ? miner.FullInjection : miner.Injection);
        var message = Loc.GetString("pdv-data-miner-detected", ("grid", Name(grid)), ("percentage", Math.Floor(battery.CurrentCharge / battery.MaxCharge * 100)));
        foreach (var channel in miner.Channels)
            _radio.SendRadioMessage(uid, message, channel, uid, jammable: false);

        if (battery.CurrentCharge > battery.MaxCharge * miner.BroadcastThreshold)
            _radio.SendRadioMessage(uid, message, miner.BroadcastChannel, uid, jammable: false);
    }
}
