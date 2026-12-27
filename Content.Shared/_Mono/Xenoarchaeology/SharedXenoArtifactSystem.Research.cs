using System.Linq;
using Content.Shared.Xenoarchaeology.Artifact.Components;

namespace Content.Shared.Xenoarchaeology.Artifact;

public abstract partial class SharedXenoArtifactSystem
{
    private void UpdatePointValue(Entity<XenoArtifactComponent> artifact, Entity<XenoArtifactNodeComponent> node)
    {
        var index = GetIndex(artifact, node);
        var prerequisites = GetPredecessorNodes((artifact, artifact.Comp), index).Count;
        var tier = Math.Min(prerequisites, artifact.Comp.MaxRewardPrerequisites);
        node.Comp.PointValue = node.Comp.BasePointValue * MathF.Pow(artifact.Comp.PrerequisiteMultiplier, tier);
    }

    public int ExtractResearch(Entity<XenoArtifactComponent> artifact, List<(string Id, int Points)> receipt)
    {
        if (!_net.IsServer)
            return 0;

        var multiplier = artifact.Comp.ResearchMultiplier;
        if (GetAllNodes(artifact).All(n => !n.Comp.Locked))
            multiplier *= artifact.Comp.CompletionMultiplier;

        var total = 0;
        foreach (var node in GetAllNodes(artifact))
        {
            if (node.Comp.Locked)
                continue;

            var value = (int) MathF.Round(node.Comp.PointValue * multiplier);
            var remaining = value - node.Comp.ConsumedResearchValue;
            if (remaining <= 0)
                continue;

            node.Comp.ConsumedResearchValue = value;
            receipt.Add((GetNodeId(node), remaining));
            total += remaining;
        }

        return total;
    }
}
