using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server.Ame.Components;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States.Calls;

public sealed class AutopilotCall : DeviceCall
{
    [PacketField(PacketFieldType.Accepts)]
    public float[] Coordinates { get; set; } = new float[2];

    [PacketField(PacketFieldType.Accepts)]
    public float Angle { get; set; } = 0f;


    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<ShuttleConsoleComponent>(entity, out var shuttle))
            return;

        packetSystem.AutopilotSystem.Autopilot((entity, shuttle), new MapCoordinates(Coordinates[0], Coordinates[1], entityMan.TransformQuery.Get(entity).Comp.MapID), new Angle(Angle));
    }
}
