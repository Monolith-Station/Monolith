using System.Globalization;
using System.Numerics;
using Robust.Shared.Audio;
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
public record struct DistrictLot(Box2i Bounds, DistrictPlace Place)
{
    public byte Roof;
    public bool Pitched;
}

[Serializable, NetSerializable]
public record struct DistrictStair(int Lot, Vector2i Tile, int From);

[Serializable, NetSerializable]
public sealed class DistrictChart
{
    public const string SectorColumns = "ABCDEFGHIJKL";
    public const int SectorSize = 50;
    public const int SectorCount = 12;
    public const int SectorExtent = SectorSize * (SectorCount / 2);

    private static string[,] Sectors = CreateSectors();

    public Vector2i Origin;
    public int Radius;
    public DistrictLayout Layout;
    public TimeSpan Deadline;
    public TimeSpan MusicStart;
    public ResolvedSoundSpecifier? CountdownMusic;
    public float MusicVolume;
    public List<DistrictLot> Lots = new(128);
    public List<Vector2i> Streets = new(80);
    public List<Vector2i> Paths = new(512);
    public List<DistrictStair> Stairs = new();
    public List<Vector2i> Tunnels = new();
    public Dictionary<Vector2i, ulong> Basement = new();

    public string? Sector(Vector2 position)
    {
        var x = (double) position.X - Origin.X;
        var y = (double) position.Y - Origin.Y;
        if (!(x >= -SectorExtent && x < SectorExtent && y >= -SectorExtent && y < SectorExtent))
            return null;

        var col = SectorCount / 2 + (int) Math.Floor(x / SectorSize);
        var row = SectorCount / 2 - 1 - (int) Math.Floor(y / SectorSize);
        return Sectors[col, row];
    }

    private static string[,] CreateSectors()
    {
        var sectors = new string[SectorCount, SectorCount];
        for (var col = 0; col < SectorCount; col++)
        {
            var letter = SectorColumns[col].ToString();
            for (var row = 0; row < SectorCount; row++)
                sectors[col, row] = letter + (row + 1).ToString(CultureInfo.InvariantCulture);
        }
        return sectors;
    }
}
