using Content.Shared.Atmos;

namespace Content.Server._Mono.Sector.Persistence;

[RegisterComponent]
public sealed partial class PoiPipeGasComponent : Component
{
    /// <summary>
    /// Each pipe node's share of the old network, consumed when its new network forms.
    /// </summary>
    [DataField(required: true)]
    public Dictionary<string, GasMixture> Contents = new();
}
