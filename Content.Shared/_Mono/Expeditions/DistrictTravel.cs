using Robust.Shared.Serialization;

namespace Content.Shared.Salvage.Expeditions;

[Serializable, NetSerializable]
public record struct DistrictTravel(TimeSpan Deadline, TimeSpan BoardingEnds, TimeSpan Journey, bool Returning);

[Serializable, NetSerializable]
public sealed class DistrictTravelMessage(DistrictTravel trip) : BoundUserInterfaceMessage
{
    public DistrictTravel Trip = trip;
}
