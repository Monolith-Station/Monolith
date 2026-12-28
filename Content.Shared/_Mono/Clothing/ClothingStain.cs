using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Clothing;

[Serializable, NetSerializable]
public enum ClothingStainVisuals : byte
{
    Stain,
}

[Serializable, NetSerializable]
public record struct ClothingStain(byte Red, byte Green, byte Blue, byte Amount);
