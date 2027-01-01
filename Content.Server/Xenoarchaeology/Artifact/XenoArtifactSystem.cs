// Mono: WizDen #33370
using Content.Server.Cargo.Systems;
using Content.Shared.Xenoarchaeology.Artifact;
using Content.Shared.Xenoarchaeology.Artifact.Components;

namespace Content.Server.Xenoarchaeology.Artifact;

/// <inheritdoc cref="SharedXenoArtifactSystem"/>
public sealed partial class XenoArtifactSystem : SharedXenoArtifactSystem
{
    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<XenoArtifactComponent, MapInitEvent>(OnArtifactMapInit);
        SubscribeLocalEvent<XenoArtifactComponent, PriceCalculationEvent>(OnCalculatePrice);
    }

    private void OnArtifactMapInit(Entity<XenoArtifactComponent> ent, ref MapInitEvent args)
    {
        Actions.AddAction(ent, ent.Comp.SelfActivateAction);
        if (ent.Comp.IsGenerationRequired)
            GenerateArtifactStructure(ent);
    }

    private void OnCalculatePrice(Entity<XenoArtifactComponent> ent, ref PriceCalculationEvent args)
    {
        var value = 0f;
        var complete = true;
        foreach (var node in GetAllNodes(ent))
        {
            if (node.Comp.Locked)
            {
                complete = false;
                continue;
            }

            value += node.Comp.PointValue;
        }

        args.Price += value * ent.Comp.PriceMultiplier * (complete ? ent.Comp.CompletionMultiplier : 1f);
    }
}
