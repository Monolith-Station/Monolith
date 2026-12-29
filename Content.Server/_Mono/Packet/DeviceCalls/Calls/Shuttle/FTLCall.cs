using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server.Ame.Components;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States.Calls;

public sealed class FTLCall : DeviceCall
{
    [PacketField(PacketFieldType.Accepts)]
    public float[] Coordinates { get; set; } = new float[2];


    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<ShuttleConsoleComponent>(entity, out var shuttle) ||
            entityMan.TransformQuery.Get(entity).Comp is not { } xform ||
            xform.GridUid is not { } grid)
            return;

        packetSystem.ShuttleSystem.TryFTLProximity(grid, new EntityCoordinates(entity, Coordinates[0], Coordinates[1]));
    }
}
