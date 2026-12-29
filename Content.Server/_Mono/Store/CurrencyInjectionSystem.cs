using System.Linq;
using Content.Server._Mono.Store.Components;
using Content.Server.Radio.EntitySystems;
using Content.Server.Store.Systems;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Store;
using Content.Shared.FixedPoint;
using Content.Shared.Store.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Store;

public sealed partial class CurrencyInjectionSystem : EntitySystem
{
    [Dependency] private StoreSystem _store = default!;
    [Dependency] private RadioSystem _radio = default!;

    public override void Initialize()
    {
        base.Initialize();
    }

    public void InjectCurrency(ProtoId<CompanyPrototype> company, Dictionary<string, FixedPoint2> amount, bool radio = true)
    {
        var query = EntityQueryEnumerator<CurrencyInjectionTargetComponent, StoreComponent>();
        while (query.MoveNext(out var uid, out var comp, out var store))
        {
            if (comp.Company != company)
                continue;
            _store.TryAddCurrency(amount, uid, store);
            if (!radio)
                continue;
            foreach (var currency in amount)
            {
                _radio.SendRadioMessage(uid, Loc.GetString(comp.InjectionAlert, ("amount", currency.Value)), comp.RadioChannel, uid);
            }
        }
    }

    public void InjectCurrency(CurrencyInjection injection, bool radio = true)
    {
        InjectCurrency(injection.Company, injection.Amount, radio);
    }

    public List<CurrencyInjection> SummariseInjections(List<CurrencyInjection> injections)
    {
        var dict = new Dictionary<ProtoId<CompanyPrototype>, CurrencyInjection>();

        foreach (var injection in injections)
        {
            if (!dict.ContainsKey(injection.Company))
            {
                dict[injection.Company] = injection;
                continue;
            }

            var amount = injection.Amount;
            foreach (var currency in amount)
            {
                if (!dict[injection.Company].Amount.ContainsKey(currency.Key))
                    dict[injection.Company].Amount.Add(currency.Key, currency.Value);
                else
                    dict[injection.Company].Amount[currency.Key] += currency.Value;
            }
        }

        return dict.Values.ToList();
    }

    public void InjectCurrency(List<CurrencyInjection> injections)
    {
        foreach (var injection in SummariseInjections(injections))
        {
            InjectCurrency(injection);
        }
    }
}
