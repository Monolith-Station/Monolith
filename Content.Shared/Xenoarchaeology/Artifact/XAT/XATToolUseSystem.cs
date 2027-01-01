// Mono: WizDen #33370
using Content.Shared.Interaction;
using Content.Shared.Tools.Components;
using Content.Shared.Tools.Systems;
using Content.Shared.Xenoarchaeology.Artifact.Components;
using Content.Shared.Xenoarchaeology.Artifact.XAT.Components;

namespace Content.Shared.Xenoarchaeology.Artifact.XAT;

/// <summary>
/// This handles <see cref="XATToolUseComponent"/>
/// </summary>
public sealed partial class XATToolUseSystem : BaseXATSystem<XATToolUseComponent>
{
    [Dependency] private SharedToolSystem _tool = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;

    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();

        XATSubscribeDirectEvent<InteractUsingEvent>(OnInteractUsing);
        XATSubscribeDirectEvent<XATToolUseDoAfterEvent>(OnToolUseComplete);
    }

    private void OnToolUseComplete(Entity<XenoArtifactComponent> artifact, Entity<XATToolUseComponent, XenoArtifactNodeComponent> node, ref XATToolUseDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || args.Target != artifact.Owner || GetNetEntity(node) != args.Node
            || args.Used is not { } tool || EntityManager.IsQueuedForDeletion(tool)
            || EntityManager.IsQueuedForDeletion(artifact) || EntityManager.IsQueuedForDeletion(args.User)
            || !_tool.HasQuality(tool, node.Comp1.RequiredTool) || !_interaction.InRangeAndAccessible(args.User, artifact.Owner))
            return;

        Trigger(artifact, node);
        args.Handled = true;
    }

    private void OnInteractUsing(Entity<XenoArtifactComponent> artifact, Entity<XATToolUseComponent, XenoArtifactNodeComponent> node, ref InteractUsingEvent args)
    {
        if (args.Handled || !TryComp<ToolComponent>(args.Used, out var tool))
            return;

        var toolUseTriggerComponent = node.Comp1;
        args.Handled = _tool.UseTool(args.Used,
            args.User,
            artifact,
            toolUseTriggerComponent.Delay,
            toolUseTriggerComponent.RequiredTool,
            new XATToolUseDoAfterEvent(GetNetEntity(node)),
            fuel: toolUseTriggerComponent.Fuel,
            tool);
    }
}
