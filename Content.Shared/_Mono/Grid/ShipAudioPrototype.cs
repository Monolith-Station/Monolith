using Robust.Shared.Audio;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Grid;

[Prototype]
public sealed partial class ShipAudioPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public SoundSpecifier SmallBurn = default!;

    [DataField(required: true)]
    public SoundSpecifier MediumBurn = default!;

    [DataField(required: true)]
    public SoundSpecifier LargeBurn = default!;

    [DataField]
    public float InteriorVolume;

    [DataField(required: true)]
    public SoundSpecifier Impact = default!;

    [DataField(required: true)]
    public SoundSpecifier Creak = default!;

    [DataField(required: true)]
    public SoundSpecifier LowStress = default!;

    [DataField(required: true)]
    public SoundSpecifier MediumStress = default!;

    [DataField(required: true)]
    public SoundSpecifier HighStress = default!;
}

[Serializable, NetSerializable]
public sealed class ShipBurnEvent(NetEntity grid, byte count, byte pitch) : EntityEventArgs
{
    public NetEntity Grid = grid;
    public byte Count = count;
    public byte Pitch = pitch;
}
