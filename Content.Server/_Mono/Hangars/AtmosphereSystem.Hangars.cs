using Content.Shared._Mono.Hangars;
using Content.Shared.Atmos;

namespace Content.Server.Atmos.EntitySystems;

public sealed partial class AtmosphereSystem
{
    [Dependency] private HangarDeckSystem _hangars = default!;

    private bool TryGetHangarAir(TransformComponent transform, EntityUid map, bool excite, out GasMixture? air)
    {
        air = null;
        if (!_hangars.TryGetDeckBelow(transform, out var deck, out var tile) ||
            _mapAtmosQuery.TryComp(map, out var atmosphere) && !atmosphere.Space)
            return false;

        air = GetTileMixture(deck, map, tile, excite);
        return air != null;
    }
}
