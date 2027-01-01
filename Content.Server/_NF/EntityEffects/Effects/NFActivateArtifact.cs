using Content.Server.Xenoarchaeology.Artifact;
using Content.Shared.EntityEffects;
using Robust.Shared.Prototypes;

namespace Content.Server.Chemistry.EntityEffects;

public sealed partial class NFActivateArtifact : EntityEffect
{
    /// <summary>
    /// Disintegrate chance
    /// </summary>
    [DataField, ViewVariables(VVAccess.ReadWrite)]
    public float ProbabilityBase = 0.012f; // MONO: 0.05 >> 0.012 (1.2%)

    /// <summary>
    /// The range around the artifact that it will spawn the entity
    /// </summary>
    [DataField]
    public float Range = 0.5f;

    public override void Effect(EntityEffectBaseArgs args)
    {
        if (args is not EntityEffectReagentArgs reagentArgs)
            return;
        args.EntityManager.System<XenoArtifactSystem>().ApplyArtifexium(reagentArgs.TargetEntity, ProbabilityBase, Range);
    }

    protected override string? ReagentEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys) =>
        null;
}
