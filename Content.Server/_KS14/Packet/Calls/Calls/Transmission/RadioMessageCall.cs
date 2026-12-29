using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Shared.Radio; // Mono
using Content.Shared.Radio.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States.Calls;

public sealed class RadioMessageCall : DeviceCall
{
    // Mono Start
    [PacketField(PacketFieldType.Accepts)]
    public string Message { get; set; } = "This is a test message.";
    [PacketField(PacketFieldType.Accepts)]
    public float Frequency { get; set; } = 145.9f;
    // Mono End

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.HasComponent<RadioSpeakerComponent>(entity))
            return;

        var frequency = (int) MathF.Round(Frequency * 10);
        if (!packetSystem.RadioSystem.Channels.TryGetValue(frequency, out var channel))
            return;

        packetSystem.RadioSystem.SendRadioMessage(entity, Message, channel, entity);
    }
}
