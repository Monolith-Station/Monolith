using Content.Shared.DoAfter;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared.SprayPainter;

[Prototype]
public sealed partial class SprayPaintGroupPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public LocId Name;

    [DataField(required: true)]
    public TimeSpan Delay;

    [DataField(required: true)]
    public int Cost;

    [DataField(required: true)]
    public EntProtoId DefaultStyle;

    [DataField(required: true)]
    public Dictionary<EntProtoId, LocId> Styles = new();

    [DataField]
    public List<EntProtoId> AdditionalTargets = new();

    [DataField]
    public Dictionary<EntProtoId, EntProtoId> StyleAliases = new();
}

[Serializable, NetSerializable]
public enum SprayPaintVisuals : byte
{
    Style,
}

[Serializable, NetSerializable]
public sealed class SprayPaintStyleMessage(ProtoId<SprayPaintGroupPrototype> group, EntProtoId style) : BoundUserInterfaceMessage
{
    public ProtoId<SprayPaintGroupPrototype> Group = group;
    public EntProtoId Style = style;
}

[Serializable, NetSerializable]
public sealed partial class SprayPaintObjectDoAfterEvent : DoAfterEvent
{
    [DataField]
    public EntProtoId Style;

    public SprayPaintObjectDoAfterEvent(EntProtoId style)
    {
        Style = style;
    }

    public override DoAfterEvent Clone() => this;
}
