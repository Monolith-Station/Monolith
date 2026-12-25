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
    /// Solid rectangles for fixtures that contain both deck and hull.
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
    /// <summary>
    /// Tile replacements and anchored obstacle changes waiting for fixture reclassification.
    /// </summary>
    internal Box2i? DirtyBounds;
}
