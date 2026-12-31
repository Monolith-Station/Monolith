using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server.Construction;

public sealed partial class FlatpackSystem
{
    public EntityUid CreateStrategicReplacement(EntProtoId equipment, EntityCoordinates position)
    {
        var pack = Spawn("StrategicReplacementFlatpack", position);
        SetupFlatpack(pack, equipment, null);
        return pack;
    }
}
