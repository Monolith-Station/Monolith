using Content.Shared.Maps;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Drill;

[RegisterComponent]
public sealed partial class ShipMiningToolComponent : Component
{
    /// <summary>Work done by one drill pass, projectile or beam pulse.</summary>
    [DataField(required: true)]
    public int Power;
}

[RegisterComponent]
public sealed partial class MineableAsteroidComponent : Component
{
    /// <summary>Only the asteroid's natural floor can break away under a mined rock.</summary>
    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> Floor;

    internal List<(Vector2i GridIndices, Tile Tile)>? Cleared;
}

internal struct RockWork
{
    public int Amount { get; private set; }

    public bool Hit(int power, int hardness)
    {
        Amount += power;
        return Amount >= hardness;
    }

    public byte Stage(int hardness) => hardness > 0 ? (byte) Math.Min(3, Amount * 4 / hardness) : (byte) 0;
}

[ByRefEvent]
internal record struct RockChippedEvent(byte Stage, bool Ship);
