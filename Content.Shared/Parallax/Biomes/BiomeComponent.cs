using Content.Shared.Parallax.Biomes.Layers;
using Content.Shared.Parallax.Biomes.Markers;
using Content.Shared.Maps;
using Content.Shared.Decals;
using Content.Shared.Procedural;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;
using Robust.Shared.Prototypes;

namespace Content.Shared.Parallax.Biomes;

[RegisterComponent, NetworkedComponent, Access(typeof(SharedBiomeSystem))]
public sealed partial class BiomeComponent : Component
{
    /// <summary>
    /// Do we load / deload.
    /// </summary>
    [DataField, ViewVariables(VVAccess.ReadWrite), Access(Other = AccessPermissions.ReadWriteExecute)]
    public bool Enabled = true;

    [ViewVariables(VVAccess.ReadWrite), DataField("seed")]
    public int Seed = -1;

    /// <summary>
    /// The underlying entity, decal, and tile layers for the biome.
    /// </summary>
    [DataField("layers")]
    public List<IBiomeLayer> Layers = new();

    public Dictionary<Vector2i, GroundChunk>? Ground;
    public readonly List<(GameTick Tick, Vector2i Origin)> GroundChanges = new();
    public GameTick FullStateTick;
    public uint TerrainRevision;
    public float AppliedWrap;
    public readonly Dictionary<Vector2i, Tile[]> NaturalTiles = new();
    public readonly HashSet<Vector2i> LoadingChunks = new();
    public GroundWrite WriteMode;

    /// <summary>
    /// Templates to use for <see cref="Layers"/>.
    /// If this is set on mapinit, it will fill out layers automatically.
    /// If not set, use <c>BiomeSystem</c> to do it.
    /// Prototype reloading will also use this.
    /// </summary>
    [DataField]
    public ProtoId<BiomeTemplatePrototype>? Template;

    /// <summary>
    /// If we've already generated a tile and couldn't deload it then we won't ever reload it in future.
    /// Stored by [Chunkorigin, Tiles]
    /// </summary>
    [DataField("modifiedTiles")]
    public Dictionary<Vector2i, HashSet<Vector2i>> ModifiedTiles = new();

    /// <summary>
    /// Decals that have been loaded as a part of this biome.
    /// </summary>
    [DataField("decals")]
    public Dictionary<Vector2i, Dictionary<uint, Vector2i>> LoadedDecals = new();

    public readonly Dictionary<uint, Decal> InitialDecals = new();

    [DataField("entities")]
    public Dictionary<Vector2i, Dictionary<EntityUid, Vector2i>> LoadedEntities = new();

    public readonly Dictionary<EntityUid, Vector2i> EntityChunks = new();
    public readonly Dictionary<EntityUid, List<IComponent>> InitialState = new();
    public readonly Queue<Vector2i> UnloadQueue = new();
    public readonly Dictionary<Vector2i, TimeSpan> LastActive = new();

    /// <summary>
    /// Currently active chunks
    /// </summary>
    [DataField("loadedChunks")]
    public HashSet<Vector2i> LoadedChunks = new();

    [DataField]
    public HashSet<Vector2i> ProcessedPointOfInterestRegions = new();

    [DataField] public bool TemplateInitialized;
    [DataField] public List<ProtoId<DungeonRoomPrototype>> PointOfInterestRooms = new();
    [DataField] public List<ProtoId<ContentTileDefinition>> PointOfInterestTiles = new();
    [DataField] public int PointOfInterestSpacing = 256;

    #region Markers

    /// <summary>
    /// Work out entire marker tiles in advance but only load the entities when in range.
    /// </summary>
    [DataField("pendingMarkers")]
    public Dictionary<Vector2i, Dictionary<string, List<Vector2i>>> PendingMarkers = new();

    /// <summary>
    /// Track what markers we've loaded already to avoid double-loading.
    /// </summary>
    [DataField]
    public Dictionary<ProtoId<BiomeMarkerLayerPrototype>, HashSet<Vector2i>> LoadedMarkers = new();

    [DataField]
    public HashSet<ProtoId<BiomeMarkerLayerPrototype>> MarkerLayers = new();

    /// <summary>
    /// One-tick forcing of marker layers to bulldoze any entities in the way.
    /// </summary>
    [DataField]
    public HashSet<ProtoId<BiomeMarkerLayerPrototype>> ForcedMarkerLayers = new();

    #endregion
}

public enum GroundWrite : byte { Edit, Generate, Unload }

[Serializable, NetSerializable]
public readonly record struct GroundChunk(ulong Natural, Dictionary<byte, Tile>? Overrides)
{
    public bool Empty => Natural == 0 && Overrides == null;
    public bool Recorded(byte offset) => (Natural & (1UL << offset)) != 0 || Overrides?.ContainsKey(offset) == true;
}
