using Robust.Shared.GameStates;
using Robust.Shared.Physics.Dynamics;

namespace Content.Shared._Mono.Hangars;

[RegisterComponent, NetworkedComponent]
public sealed partial class HangarDeckComponent : Component
{
    /// <summary>
    /// Grid fixtures whose entire footprint is hangar deck.
    /// </summary>
    internal HashSet<Fixture> PassableFixtures = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Original tile footprints of fixtures with passable deck space.
    /// </summary>
    internal Dictionary<string, (Fixture Fixture, Box2i Area)> DeckFixtures = new();

    /// <summary>
    /// Mixed fixtures with a narrower solid footprint during grid collisions.
    /// </summary>
    internal Dictionary<string, (Fixture Fixture, Box2 Full, Box2 Solid)> Mixed = new();

    /// <summary>
    /// Solid runs for colliders with deck between sections of hull.
    /// </summary>
    internal Dictionary<Fixture, List<Box2>> Split = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Fixture changes waiting to be classified, coalesced by ID.
    /// </summary>
    internal HashSet<string> PendingFixtures = new();

    /// <summary>
    /// Grid-local search bounds for ships passing over loose objects.
    /// </summary>
    internal Box2i? DeckBounds;

    internal bool NeedsFullScan = true;
    internal bool NeedsPrune;
    internal Box2i? LostDeckBounds;
}
