using Content.Shared._Mono.Expeditions;
using Robust.Shared.Serialization;

namespace Content.Shared.Salvage.Expeditions;

[Serializable, NetSerializable]
public record struct DistrictTravel(TimeSpan Deadline, TimeSpan BoardingEnds, TimeSpan Journey, bool Returning,
    DistrictLayout Layout);

[Flags, Serializable, NetSerializable]
public enum DistrictOrders : byte
{
    None = 0,
    Lab = 1,
    Surplus = 2,
    Freight = 4,
    Relay = 8,
    Override = 16,
    Jammer = 32,
    Safe = 64,
    Disarm = 128,
    North = Lab | Relay | Override,
    South = Surplus | Jammer | Safe,
    Warehouse = Freight | Disarm,
}

[Serializable, NetSerializable]
public sealed class RequestDistrictChartMessage(TimeSpan deadline) : BoundUserInterfaceMessage
{
    public TimeSpan Deadline = deadline;
}

[Serializable, NetSerializable]
public sealed class DistrictChartMessage(DistrictChart chart) : BoundUserInterfaceMessage
{
    public DistrictChart Chart = chart;
}

[Serializable, NetSerializable]
public sealed class DistrictTravelMessage(DistrictTravel trip) : BoundUserInterfaceMessage
{
    public DistrictTravel Trip = trip;
}

[Serializable, NetSerializable]
public sealed class DistrictDistressMessage(DistrictTravel trip) : BoundUserInterfaceMessage
{
    public DistrictTravel Trip = trip;
}

[Serializable, NetSerializable]
public sealed class CollectDistrictRewardMessage(int amount) : BoundUserInterfaceMessage
{
    public int Amount = amount;
}
