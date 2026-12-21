using Robust.Shared.Prototypes;

namespace Content.Shared.Polymorph;

public sealed partial record PolymorphConfiguration
{
    [DataField(serverOnly: true)]
    public EntProtoId? EffectProto;

    [DataField(serverOnly: true)]
    public LocId? EnterPopup;

    [DataField(serverOnly: true)]
    public LocId? ExitPopup = "polymorph-revert-popup-generic";

    [DataField(serverOnly: true)]
    public bool RevertOnDelete;

    [DataField(serverOnly: true)]
    public bool? IgnoreAllowRepeatedMorphs;
}
