using System.Numerics;
using Content.Shared.Damage.Prototypes;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Robust.Shared.Utility;

namespace Content.Shared._Mono.Clothing;

[Serializable, NetSerializable]
public record struct WallSplatter(TimeSpan Expires, Color Tint, byte Diameter, byte Variant, byte Slot, Direction Face)
{
    public bool IsFacing(Vector2 observer) => Vector2.Dot(observer, Face.ToVec()) < 0;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class ShotSplatterComponent : Component
{
    [AutoNetworkedField]
    public Direction Direction;

    [AutoNetworkedField]
    public byte Variant;

    [AutoNetworkedField]
    public byte Diameter;

    [AutoNetworkedField]
    public Color Tint;

    [AutoNetworkedField]
    public WallSplatter[] WallMarks = [];

    public TimeSpan? Runoff => WallMarks.Length == 0 ? null : WallMarks[^1].Expires;

    public TimeSpan NextRefresh;

    public static Vector2 GetObserverOffset(SharedTransformSystem transform, TransformComponent wall, MapCoordinates observer)
    {
        if (wall.GridUid is not { } grid || wall.MapID != observer.MapId)
            return Vector2.Zero;

        return (-transform.GetWorldRotation(grid)).RotateVec(observer.Position - transform.GetWorldPosition(wall));
    }
}

[Prototype]
public sealed partial class ShotSplatterPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public SpriteSpecifier.Rsi[] Sprites = default!;

    [DataField(required: true)]
    public int FloorOffsetPixels;

    [DataField(required: true)]
    public Vector2i[] WallOffsets = default!;

    [DataField(required: true)]
    public int MinDiameter;

    [DataField(required: true)]
    public int FloorDiameter;

    [DataField(required: true)]
    public int WallDiameter;

    [DataField(required: true)]
    public int WallMinDiameter;

    [DataField(required: true)]
    public int PiercingWallMinDiameter;

    [DataField(required: true)]
    public float PiercingWallSizeExponent;

    [DataField(required: true)]
    public float WallFullDamage;

    [DataField(required: true)]
    public float NearbyWallChanceDamage;

    [DataField(required: true)]
    public float NearbyWallRange;

    [DataField(required: true)]
    public TimeSpan SpreadWindow;

    [DataField(required: true)]
    public int MaxPendingSpreads;

    [DataField(required: true)]
    public ProtoId<DamageTypePrototype>[] ImpactTypes = default!;

    [DataField(required: true)]
    public float FullDamage;

    [DataField(required: true)]
    public float WallChanceExponent;

    [DataField(required: true)]
    public float WallRange;

    [DataField(required: true)]
    public float WallFraction;

    [DataField(required: true)]
    public TimeSpan RefreshInterval;

    [DataField(required: true)]
    public TimeSpan DryFloorLifetime;

    [DataField(required: true)]
    public int MaxDryFloors;

    [DataField(required: true)]
    public TimeSpan RunoffDelay;

    [DataField(required: true)]
    public int MaxActiveWalls;

    [DataField(required: true)]
    public int MaxWallVolume;

    [DataField(required: true)]
    public int RunoffRetryBudget;
}
