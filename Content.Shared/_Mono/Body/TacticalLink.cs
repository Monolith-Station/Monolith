using Content.Shared.Actions;
using Content.Shared.Radio;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Body;

[RegisterComponent, NetworkedComponent]
public sealed partial class TacticalLinkComponent : Component
{
    [DataField(required: true)] public EntProtoId Action;
    [DataField(required: true)] public TimeSpan Lifetime;
    [DataField(required: true)] public Dictionary<TacticalMark, SoundSpecifier> Sounds = new();
    [DataField] public EntProtoId? SettingsAction;
    [DataField] public ProtoId<RadioChannelPrototype>? HandheldChannel;
    [DataField] public bool Advanced;
    [DataField] public TacticalMark[] Marks = [TacticalMark.Position, TacticalMark.Danger, TacticalMark.Rally, TacticalMark.Medical];
    public EntityUid? ActionId;
    public EntityUid? SettingsId;
    public string? Channel;
    public int? Frequency;
    public TacticalMark Mark;
    public bool Configuring;
    public TimeSpan LastPing;
    public MapCoordinates LastPosition;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class MotionTrailComponent : Component
{
    [DataField(required: true)] public TimeSpan Lifetime;
    [DataField(required: true)] public float Resolution;
}

public sealed partial class TacticalPingEvent : WorldTargetActionEvent;
public sealed partial class TacticalSettingsEvent : InstantActionEvent;

[Serializable, NetSerializable]
public enum TacticalMark : byte
{
    Position,
    Danger,
    Rally,
    Medical,
    Contact,
    Scrap,
}

[Serializable, NetSerializable]
public sealed class OpenTacticalSettingsEvent(string[] channels, string? selected, int? frequency, int defaultFrequency, TacticalMark mark) : EntityEventArgs
{
    public bool NetworkOnly;
    public TacticalMark[] Marks = [];
    public string[] Channels = channels;
    public string? Selected = selected;
    public int? Frequency = frequency;
    public int DefaultFrequency = defaultFrequency;
    public TacticalMark Mark = mark;
}

[Serializable, NetSerializable]
public sealed class SetTacticalSettingsEvent(string? channel, int? frequency, TacticalMark mark) : EntityEventArgs
{
    public string? Channel = channel;
    public int? Frequency = frequency;
    public TacticalMark Mark = mark;
}

[Serializable, NetSerializable]
public sealed class TacticalMarkerEvent(MapCoordinates point, NetCoordinates? anchor, TimeSpan lifetime, TacticalMark mark, NetEntity sender) : EntityEventArgs
{
    public MapCoordinates Point = point;
    public NetCoordinates? Anchor = anchor;
    public TimeSpan Lifetime = lifetime;
    public TacticalMark Mark = mark;
    public NetEntity Sender = sender;
}
