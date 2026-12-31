namespace Content.Shared.Damage;

public sealed partial class DamageableSystem
{
    public void ApplyDeferredTrauma(Entity<DamageableComponent> patient, DamageSpecifier tick)
    {
        if (!tick.AnyPositive())
            return;
        var damage = patient.Comp.Damage.DamageDict;
        foreach (var (type, amount) in tick.DamageDict)
            damage[type] = damage.GetValueOrDefault(type) + amount;
        DamageChanged(patient, patient.Comp, tick, interruptsDoAfters: false, canSever: false);
    }
}
