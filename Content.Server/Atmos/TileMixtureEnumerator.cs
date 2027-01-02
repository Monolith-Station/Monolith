using System.Diagnostics.CodeAnalysis;
using Content.Server.Atmos.EntitySystems;
using Content.Shared.Atmos;

namespace Content.Server.Atmos;

public struct TileMixtureEnumerator
{
    public readonly TileAtmosphere?[] Tiles;
    public int Index = 0;
    private readonly AirLinks? _links;

    public static readonly TileMixtureEnumerator Empty = new(Array.Empty<TileAtmosphere>());

    internal TileMixtureEnumerator(TileAtmosphere?[] tiles, AirLinks? links = null)
    {
        Tiles = tiles;
        _links = links;
    }

    public bool MoveNext([NotNullWhen(true)] out GasMixture? mix)
    {
        while (Index < Tiles.Length)
        {
            var i = Index++;
            mix = (Tiles[i] ?? _links?.Edges[i].Tile)?.Air;
            if (mix != null)
                return true;
        }

        mix = null;
        return false;
    }
}
