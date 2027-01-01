using System.Numerics;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._Mono.ArmoredVehicle;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class ArmoredVehicleSpawnComponent : Component
{
    [DataField(required: true)] public EntProtoId<ArmoredVehicleComponent> Vehicle;
    [DataField(required: true)] public TimeSpan RespawnDelay;
    [DataField(required: true)] public TimeSpan AbandonDelay;
    [DataField(required: true)] public TimeSpan CheckInterval;
    [DataField(required: true)] public float HomeRadius;
    [DataField(required: true)] public Vector2 Clearance;

    [DataField] public EntityUid? Active;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan? RespawnAt;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan? AbandonedAt;

    [AutoPausedField] public TimeSpan NextCheck;
}
