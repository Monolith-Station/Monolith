using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Expeditions;

[Serializable, NetSerializable]
public enum DistrictPlace : byte
{
    Building,
    Warehouse,
    Laboratory,
    Surplus,
    Clinic,
    Camp,
    Plaza,
    Works,
    Shelter,
    Hospital,
    Park,
    Housing,
    Office,
    Grocer,
    Cafe,
    Tailor,
    Garage,
    Bookshop,
    Workshop,
    Diner,
    PostOffice,
    Classroom,
    Florist,
    Arcade,
    Pub,
    Practice,
}

[Serializable, NetSerializable]
public record struct DistrictLot(Box2i Bounds, DistrictPlace Place);

[Serializable, NetSerializable]
public sealed class DistrictChart
{
    public Vector2i Origin;
    public int Radius;
    public DistrictLayout Layout;
    public TimeSpan Deadline;
    public List<DistrictLot> Lots = new(128);
    public List<Vector2i> Streets = new(80);
    public List<Vector2i> Paths = new(512);
}
