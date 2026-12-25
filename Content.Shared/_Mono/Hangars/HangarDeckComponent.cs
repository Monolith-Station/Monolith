using Robust.Shared.GameStates;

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
}
