using Content.Shared._Mono.Body;
using Content.Shared.Radio;
using Content.Shared.Radio.Components;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;

namespace Content.Server.Radio.EntitySystems;

public sealed partial class RadioSystem
{
    [Dependency] private SharedAudioSystem _markerAudio = default!;

    public bool SendMarker(EntityUid sender, EntityUid source, RadioChannelPrototype channel, TacticalMarkerEvent marker, int? custom)
    {
        var frequency = custom ?? GetFrequency(sender, channel);
        var send = new RadioSendAttemptEvent(channel, source, frequency);
        RaiseLocalEvent(ref send);
        RaiseLocalEvent(source, ref send);
        var origin = Transform(source);
        if (send.Cancelled || !channel.LongRange && !_exemptQuery.HasComp(source) && !HasActiveServer(origin.MapID, channel.ID))
            return false;

        if (custom != null)
        {
            var implants = EntityQueryEnumerator<TacticalLinkComponent, ActorComponent>();
            while (implants.MoveNext(out var user, out var link, out var actor))
            {
                if (link.Advanced && link.Frequency == custom && link.HandheldChannel?.Id == channel.ID)
                    DeliverMarker(source, user, actor, link, channel, marker);
            }
            return true;
        }

        var query = EntityQueryEnumerator<WearingHeadsetComponent, ActorComponent>();
        while (query.MoveNext(out var user, out var worn, out var actor))
        {
            var receiver = worn.Headset;
            if (!TryComp<ActiveRadioComponent>(receiver, out var radio) || !radio.Channels.Contains(channel.ID) ||
                !TryComp<TacticalLinkComponent>(user, out var link) && !TryComp(receiver, out link) ||
                link.Frequency != null || GetFrequency(receiver, channel) != frequency)
                continue;
            DeliverMarker(source, receiver, actor, link, channel, marker);
        }
        return true;
    }

    private void DeliverMarker(EntityUid source, EntityUid receiver, ActorComponent actor, TacticalLinkComponent link,
        RadioChannelPrototype channel, TacticalMarkerEvent marker)
    {
        var origin = Transform(source);
        var target = Transform(receiver);
        if (target.MapID != origin.MapID || channel.MaxRange is > 0 &&
            (!origin.Coordinates.TryDistance(EntityManager, target.Coordinates, out var range) || range > channel.MaxRange.Value))
            return;
        var receive = new RadioReceiveAttemptEvent(channel, source, receiver);
        RaiseLocalEvent(ref receive);
        RaiseLocalEvent(receiver, ref receive);
        if (receive.Cancelled)
            return;
        RaiseNetworkEvent(marker, actor.PlayerSession);
        if (link.Sounds.TryGetValue(marker.Mark, out var sound))
            _markerAudio.PlayGlobal(sound, actor.PlayerSession);
    }
}
