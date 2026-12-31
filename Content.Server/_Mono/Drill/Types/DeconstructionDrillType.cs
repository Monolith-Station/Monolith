using JetBrains.Annotations;

namespace Content.Server._Mono.Drill.Types;

[UsedImplicitly]
public sealed partial class DeconstructionDrillType : DrillType
{
    public override void Drill(EntityUid drilled, EntityUid drill, ShipDrillSystem shipDrill, EntityManager manager)
    {
        shipDrill.DrillDeconstructible(drilled);
    }
}
