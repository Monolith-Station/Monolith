using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sandbox;

[DataDefinition, Serializable, NetSerializable]
public sealed partial class SandboxCosts
{
    [DataField(required: true)] public byte Active;
    [DataField(required: true)] public byte SemiActive;
    [DataField(required: true)] public byte Passive;
    [DataField(required: true)] public byte Cursor;
    [DataField(required: true)] public byte Link;
    [DataField(required: true)] public byte Weave;
    [DataField(required: true)] public byte Loiter;
    [DataField(required: true)] public byte Route;
    [DataField(required: true)] public byte Tracks;
    [DataField(required: true)] public byte Company;
    [DataField(required: true)] public byte Formation;
    [DataField(required: true)] public byte Decoys;

    public int Guidance(SandboxMode mode) => mode switch
    {
        SandboxMode.Active => Active,
        SandboxMode.SemiActive => SemiActive,
        SandboxMode.Passive => Passive,
        SandboxMode.Cursor => Cursor,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    public int PerMissile(SandboxMode mode, bool link, bool weave, bool loiter, bool route, bool tracks, bool company, int count)
    {
        return Guidance(mode) + (link ? Link : 0) + (weave ? Weave : 0) + (loiter ? Loiter : 0) +
               (route ? Route : 0) + (tracks ? Tracks : 0) + (company ? Company : 0) + (count > 1 ? Formation : 0);
    }

    public int Defense(SandboxRound round) => round is SandboxRound.BVCM or SandboxRound.Atlant ? Decoys : 0;
}
