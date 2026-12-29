using Content.Server._Mono.GameRule.Components;
using Content.Server._Mono.Store;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Store;
using Robust.Shared.Timing;

namespace Content.Server._Mono.GameRule.Systems;

public sealed partial class SectorControlIncentiveRuleSystem : EntitySystem
{
    [Dependency] private CurrencyInjectionSystem _injection = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<SectorControlIncentiveRuleComponent>();
        while (query.MoveNext(out var comp))
        {
            if (comp.LastUpdate + comp.Interval > _timing.CurTime) // not enough time has passed
                continue;

            comp.LastUpdate = _timing.CurTime;

            var poiQuery = EntityQueryEnumerator<StrategicOutpostComponent>();
            var injections = new List<CurrencyInjection>();

            while (poiQuery.MoveNext(out var stratComp))
            {
                if (stratComp.Owner == null || !comp.Injections.ContainsKey(stratComp.Owner.Value))
                    continue;

                var injection = comp.Injections[stratComp.Owner.Value];
                injections.Add(new CurrencyInjection(injection.Company, injection.Amount)); // shallow copy to prevent mutation
            }
            if (injections.Count > 0)
                _injection.InjectCurrency(injections);
        }
    }
}