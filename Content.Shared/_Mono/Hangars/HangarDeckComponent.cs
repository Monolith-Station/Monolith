using Robust.Shared.GameStates;
using Robust.Shared.Physics.Dynamics;

namespace Content.Shared._Mono.Hangars;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class HangarDeckComponent : Component
{
    /// <summary>
    /// Deck cells blocked by anchored structures, including those outside the viewer's PVS.
    /// </summary>
    [AutoNetworkedField]
    public HashSet<Vector2i> BlockedTiles = new();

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
    /// Set only for grids owned by the server's native contact provider.
    /// </summary>
    internal bool NativeContacts;

    /// <summary>
    /// Server-side deck membership, pickup area and pending radar changes, independent of fixtures.
    /// </summary>
    internal DeckIndex? Index;

    internal sealed class DeckIndex
    {
        public HashSet<Vector2i> Tiles = new();
        public HashSet<Vector2i> Pending = new();
        public Box2i? Bounds;
        public bool Initialized;
    }

    internal bool NeedsFullScan = true;
    internal bool NeedsPrune;
    /// <summary>
    /// Tile replacements and anchored obstacle changes waiting for fixture reclassification.
    /// </summary>
    internal Box2i? DirtyBounds;
}
