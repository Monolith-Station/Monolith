using Content.Shared.Kitchen.Components;
using Content.Shared.Xenoarchaeology.Artifact.Components;

namespace Content.Shared.Xenoarchaeology.Artifact.XAT;

[RegisterComponent]
public sealed partial class XATMicrowaveComponent : Component;

public sealed partial class XATMicrowaveSystem : BaseXATSystem<XATMicrowaveComponent>
{
    public override void Initialize()
    {
        base.Initialize();
        XATSubscribeDirectEvent<BeingMicrowavedEvent>(OnMicrowaved);
    }

    private void OnMicrowaved(Entity<XenoArtifactComponent> artifact, Entity<XATMicrowaveComponent, XenoArtifactNodeComponent> node, ref BeingMicrowavedEvent args)
    {
        if (args.BeingIrradiated)
            Trigger(artifact, node);
    }
}
