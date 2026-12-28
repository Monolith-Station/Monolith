using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Crocus;

[Serializable, NetSerializable]
public sealed partial class CrocusRelayEvent : SimpleDoAfterEvent;
