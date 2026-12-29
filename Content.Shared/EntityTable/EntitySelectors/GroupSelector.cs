using Robust.Shared.Prototypes;
using Robust.Shared.Random; // Mono

namespace Content.Shared.EntityTable.EntitySelectors;

/// <summary>
/// Gets the spawns from one of the child selectors, based on the weight of the children
/// </summary>
public sealed partial class GroupSelector : EntityTableSelector
{
    [DataField(required: true)]
    public List<EntityTableSelector> Children = new();

    protected override IEnumerable<EntProtoId> GetSpawnsImplementation(System.Random rand,
        IEntityManager entMan,
        IPrototypeManager proto)
    {
        // Mono Start
        double total = 0;
        foreach (var child in Children)
            total += child.Weight;

        var roll = rand.NextFloat() * (float) total;
        var accumulated = 0f;
        foreach (var child in Children)
        {
            accumulated += child.Weight;
            if (accumulated >= roll)
                return child.GetSpawns(rand, entMan, proto);
        }

        throw new InvalidOperationException("Invalid weighted pick");
        // Mono End
    }
}
