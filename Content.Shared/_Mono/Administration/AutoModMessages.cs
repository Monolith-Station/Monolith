using Content.Shared.Eui;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Administration;

[Serializable, NetSerializable]
public enum AutoModAction : byte
{
    Default,
    Disabled,
    Block,
    Kick,
    TemporaryBan,
    PermanentBan,
}

[Serializable, NetSerializable]
public sealed record AutoModRule(string Pattern, bool Regex, AutoModAction Action, uint Minutes, string Reason);

[Serializable, NetSerializable]
public sealed class AutoModState : EuiStateBase
{
    public int Revision;
    public AutoModRule[] Rules = [];
    public int HeadsetCount;
    public bool ReadOnly;
    public string? Error;
}

[Serializable, NetSerializable]
public sealed class AutoModEdit(int revision, int index, AutoModRule? rule) : EuiMessageBase
{
    public int Revision = revision;
    public int Index = index;
    public AutoModRule? Rule = rule;
}
