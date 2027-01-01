using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;

namespace Content.Shared.Fluids;

public abstract partial class SharedPuddleSystem
{
    public string[] GetEvaporatingReagents(Solution solution)
    {
        var evaporatingReagents = new List<string>();
        foreach (ReagentPrototype solProto in solution.GetReagentPrototypes(_prototypeManager).Keys)
        {
            if (solProto.EvaporationSpeed > FixedPoint2.Zero)
                evaporatingReagents.Add(solProto.ID);
        }
        return evaporatingReagents.ToArray();
    }

    public string[] GetAbsorbentReagents(Solution solution)
    {
        var absorbentReagents = new List<string>();
        foreach (ReagentPrototype solProto in solution.GetReagentPrototypes(_prototypeManager).Keys)
        {
            if (solProto.Absorbent)
                absorbentReagents.Add(solProto.ID);
        }
        return absorbentReagents.ToArray();
    }

    // Mono Start
    public bool CanFullyEvaporate(Solution solution)
    {
        return GetEvaporatingVolume(solution) == solution.Volume;
    }

    protected FixedPoint2 GetEvaporatingVolume(Solution solution)
    {
        var total = FixedPoint2.Zero;
        foreach (var (reagent, quantity) in solution.Contents)
        {
            if (_prototypeManager.Index<ReagentPrototype>(reagent.Prototype).EvaporationSpeed > FixedPoint2.Zero)
                total += quantity;
        }

        return total;
    }
    // Mono End

    /// <summary>
    /// Gets the evaporating speed of the reagents within a solution.
    /// The speed at which a solution evaporates is the sum of the speed of all evaporating reagents in it.
    /// </summary>
    public Dictionary<string, FixedPoint2> GetEvaporationSpeeds(Solution solution)
    {
        var evaporatingSpeeds = new Dictionary<string, FixedPoint2>();
        // Mono Start
        foreach (var (reagent, _) in solution.Contents)
        {
            var proto = _prototypeManager.Index<ReagentPrototype>(reagent.Prototype);
            if (proto.EvaporationSpeed > FixedPoint2.Zero)
                evaporatingSpeeds.TryAdd(proto.ID, proto.EvaporationSpeed);
        }
        // Mono End
        return evaporatingSpeeds;
    }
}
