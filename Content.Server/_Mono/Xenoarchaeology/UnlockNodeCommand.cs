using Content.Server.Administration;
using Content.Server.Administration.Logs;
using Content.Shared.Administration;
using Content.Shared.Database;
using Content.Shared.Xenoarchaeology.Artifact.Components;
using Robust.Shared.Console;

namespace Content.Server.Xenoarchaeology.Artifact;

[AdminCommand(AdminFlags.Debug)]
public sealed partial class UnlockNodeCommand : LocalizedEntityCommands
{
    [Dependency] private IAdminLogManager _adminLog = default!;

    public override string Command => "unlocknode";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        var actor = (object?) shell.Player ?? "server console";
        if (args.Length != 2)
        {
            _adminLog.Add(LogType.ArtifactNode, $"{actor:actor} unlocknode rejected: invalid arguments");
            shell.WriteError(Help);
            return;
        }

        if (!NetEntity.TryParse(args[0], out var artifactId) || !EntityManager.TryGetEntity(artifactId, out var artifact)
            || !EntityManager.TryGetComponent<XenoArtifactComponent>(artifact, out var graph)
            || !NetEntity.TryParse(args[1], out var nodeId) || !EntityManager.TryGetEntity(nodeId, out var node)
            || !EntityManager.TryGetComponent<XenoArtifactNodeComponent>(node, out var component)
            || component.Attached != artifact)
        {
            _adminLog.Add(LogType.ArtifactNode, $"{actor:actor} unlocknode rejected: invalid artifact or node");
            shell.WriteError(Loc.GetString("cmd-parse-failure-unlocknode-invalid-entity"));
            return;
        }

        var wasLocked = component.Locked;
        EntityManager.System<XenoArtifactSystem>().SetNodeUnlocked((artifact.Value, graph), (node.Value, component));
        var result = !wasLocked ? "already unlocked" : component.Locked ? "blocked" : "unlocked";
        _adminLog.Add(LogType.ArtifactNode, LogImpact.Medium,
            $"{actor:actor} unlocknode on {EntityManager.ToPrettyString(artifact.Value)} node {EntityManager.ToPrettyString(node.Value)}: {result}");
        if (!wasLocked)
            shell.WriteLine(Loc.GetString("cmd-unlocknode-already-unlocked"));
        else if (component.Locked)
            shell.WriteError(Loc.GetString(graph.Suppressed ? "cmd-unlocknode-contained" : "cmd-unlocknode-blocked"));
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        if (args.Length == 1)
            return CompletionResult.FromHintOptions(CompletionHelper.Components<XenoArtifactComponent>(args[0]), Loc.GetString("cmd-unlocknode-artifact-hint"));

        if (args.Length != 2 || !NetEntity.TryParse(args[0], out var id) || !EntityManager.TryGetEntity(id, out var uid)
            || !EntityManager.TryGetComponent<XenoArtifactComponent>(uid, out var graph))
            return CompletionResult.Empty;

        var system = EntityManager.System<XenoArtifactSystem>();
        var options = new List<CompletionOption>();
        foreach (var node in system.GetAllNodes((uid.Value, graph)))
        {
            if (node.Comp.Locked)
                options.Add(new CompletionOption(EntityManager.GetNetEntity(node).ToString(), system.GetNodeId(node)));
        }

        return CompletionResult.FromHintOptions(options, Loc.GetString("cmd-unlocknode-node-hint"));
    }
}
