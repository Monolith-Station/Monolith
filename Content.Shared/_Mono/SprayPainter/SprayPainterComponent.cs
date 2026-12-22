using Content.Shared.Decals;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared.SprayPainter.Components;

public sealed partial class SprayPainterComponent
{
    [AutoNetworkedField]
    public DecalPaintMode DecalMode;

    [AutoNetworkedField]
    public DecalSettings Decals = new("Arrows", null, 0, true, false);

    [DataField]
    public SoundSpecifier? DecalModeSound;

    [DataField]
    public float DecalRadius = 0.75f;

    [DataField]
    public TimeSpan DecalDelay;

    public TimeSpan NextDecal;

    [DataField]
    public int AirlockCost;

    [DataField]
    public int PipeCost;

    [DataField]
    public int DecalCost;

    [DataField]
    public TimeSpan FreshPaintDuration;

    /// <summary>
    /// Only selections that differ from the group's default are sent.
    /// </summary>
    [AutoNetworkedField]
    public Dictionary<ProtoId<SprayPaintGroupPrototype>, EntProtoId> Styles = new();

    public EntProtoId GetStyle(SprayPaintGroupPrototype group)
    {
        return Styles.TryGetValue(group.ID, out var style) && group.Styles.ContainsKey(style)
            ? style
            : group.DefaultStyle;
    }

    /// <summary>
    /// Local menu position. Switching tabs has no effect on how the tool behaves.
    /// </summary>
    public int SelectedTab;
    public string? SelectedGroup;
}

[Serializable, NetSerializable]
public enum DecalPaintMode : byte
{
    Off,
    Add,
    Remove,
}

[Serializable, NetSerializable]
public record struct DecalSettings(ProtoId<DecalPrototype> Prototype, Color? Tint, int Degrees, bool Snap, bool Sample);

[Serializable, NetSerializable]
public sealed class SprayPainterDecalMessage : BoundUserInterfaceMessage
{
    public ProtoId<DecalPrototype>? Prototype;
    public Color? Tint;
    public bool SetTint;
    public int? Degrees;
    public bool? Snap;
    public bool? Sample;

    public DecalSettings ApplyTo(DecalSettings current) => new(
        Prototype ?? current.Prototype,
        SetTint ? Tint : current.Tint,
        Degrees % 360 ?? current.Degrees,
        Snap ?? current.Snap,
        Sample ?? current.Sample);
}
