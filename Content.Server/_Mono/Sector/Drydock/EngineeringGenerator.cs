namespace Content.Server.Power.Generator;

public sealed partial class GeneratorSystem
{
    internal void RestoreDrydockFraction(SolidFuelGeneratorAdapterComponent adapter, float amount)
    {
        adapter.FractionalMaterial = amount;
    }

    internal void RestoreDrydockFractions(ChemicalFuelGeneratorAdapterComponent adapter, Dictionary<string, float> amounts)
    {
        adapter.FractionalReagents.Clear();
        foreach (var (reagent, amount) in amounts)
            adapter.FractionalReagents.Add(reagent, amount);
    }
}
