namespace Content.Shared._Mono.Sector.Datums;

public static class StrategicCircuit
{
    public const int Width = 4;
    public const int Size = Width * Width;
    public const int All = (1 << Size) - 1;
    private const int LeftColumn = 0x1111;
    private const int RightColumn = 0x8888;

    public static int Toggle(int switches)
    {
        var left = (switches & ~LeftColumn) >> 1;
        var right = (switches & ~RightColumn) << 1;
        return (switches ^ left ^ right ^ (switches >> Width) ^ (switches << Width)) & All;
    }
}
