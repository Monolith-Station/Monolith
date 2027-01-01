using System.Numerics;
using Content.Shared.Atmos.Components;

namespace Content.Shared._Mono.Atmos;

public static class PipeLayerPlacement
{
    public const int PixelsPerTile = 32;
    public const float Spacing = 5f / PixelsPerTile;

    public static float Offset(AtmosPipeLayer layer) => layer switch
    {
        AtmosPipeLayer.Secondary => Spacing,
        AtmosPipeLayer.Tertiary => -Spacing,
        AtmosPipeLayer.Quaternary => 2 * Spacing,
        AtmosPipeLayer.Quinary => -2 * Spacing,
        _ => 0,
    };

    public static AtmosPipeLayer FromCursor(Vector2 offset)
    {
        var distance = offset.LengthSquared();
        if (distance <= Spacing * Spacing)
            return AtmosPipeLayer.Primary;

        var positive = offset.X + offset.Y >= 0;
        if (distance <= 4 * Spacing * Spacing)
            return positive ? AtmosPipeLayer.Secondary : AtmosPipeLayer.Tertiary;

        return positive ? AtmosPipeLayer.Quaternary : AtmosPipeLayer.Quinary;
    }
}
