using Content.Server.Chat.Managers;
using Content.Shared.Interaction;
using Content.Shared.Materials;
using Content.Shared.Xenoarchaeology.Artifact.Components;
using Content.Shared.Xenoarchaeology.Artifact.XAT;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Xenoarchaeology;

[RegisterComponent]
public sealed partial class WreckSurveyArtifactComponent : Component;

[RegisterComponent]
public sealed partial class XATConductivityComponent : Component
{
    [DataField] public float Min;
    [DataField] public float Max = float.MaxValue;
}

public sealed partial class XATConductivitySystem : BaseXATSystem<XATConductivityComponent>
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IChatManager _chat = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<WreckSurveyArtifactComponent, InteractUsingEvent>(OnContact);
    }

    private void OnContact(Entity<WreckSurveyArtifactComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !TryComp<XenoArtifactComponent>(ent, out var artifact) ||
            !TryComp<PhysicalCompositionComponent>(args.Used, out var sample))
            return;

        var total = 0f;
        var volume = 0;
        foreach (var (id, amount) in sample.MaterialComposition)
        {
            if (amount <= 0 || !_prototypes.TryIndex(id, out var material))
                continue;

            total += amount * material.Properties.ElectricalConductivity;
            volume += amount;
        }

        if (volume == 0)
            return;

        args.Handled = true;
        var conductivity = total / volume;
        string? response = null;
        Entity<XenoArtifactComponent> target = (ent, artifact);
        foreach (var node in XenoArtifact.GetAllNodes(target))
        {
            if (!TryComp<XATConductivityComponent>(node, out var band) || conductivity < band.Min ||
                conductivity >= band.Max || !CanTrigger(target, node))
                continue;

            Trigger(target, (node.Owner, band, node.Comp));
            response = XenoArtifact.GetNodeId(node);
            break;
        }

        if (TryComp<ActorComponent>(args.User, out var actor))
        {
            var key = response == null ? "wreck-artifact-no-response" : "wreck-artifact-response";
            _chat.DispatchServerMessage(actor.PlayerSession, Loc.GetString(key, ("sample", Name(args.Used)),
                ("value", conductivity.ToString("0.##")), ("node", response ?? string.Empty)), suppressLog: true);
        }
    }
}
