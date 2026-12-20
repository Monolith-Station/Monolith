using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Shipyard;

[Serializable, NetSerializable]
public record struct ShipyardRepairQuote(NetEntity Shuttle, int Tiles, int Equipment, int Price);

[Serializable, NetSerializable]
public sealed class ShipyardRepairMessage : BoundUserInterfaceMessage
{
    public ShipyardRepairQuote? Quote;
}
