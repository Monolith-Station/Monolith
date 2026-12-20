// Mono
using Content.Server.Administration;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.Power.EntitySystems;
using Content.Server.Power.Nodes;
using Content.Shared.Administration;
using Robust.Shared.Console;

namespace Content.Server.Power.Commands;

[AdminCommand(AdminFlags.Debug)]
public sealed partial class DockCableCommand : LocalizedCommands
{
    [Dependency] private IEntityManager _entities = default!;

    public override string Command => "dockcable";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        var refresh = false;
        EntityUid? source = null;
        EntityUid? target = null;
        EntityUid? grid = null;
        var tile = Vector2i.Zero;
        switch (args)
        {
            case ["info" or "scan"]:
                break;
            case ["refresh" or "cleanup"]:
                refresh = true;
                break;
            case ["cable" or "check", var entity] when TryEntity(entity, out source):
                refresh = args[0] == "check";
                break;
            case ["test", var a, var b] when TryEntity(a, out source) && TryEntity(b, out target):
                break;
            case ["tile", var id, var x, var y] when TryEntity(id, out grid) && int.TryParse(x, out tile.X) && int.TryParse(y, out tile.Y):
                break;
            default:
                shell.WriteError(Help);
                return;
        }

        var docks = _entities.System<DockCableSystem>();
        var groups = _entities.System<NodeGroupSystem>();
        var count = 0;
        foreach (var port in docks.Ports)
        {
            if (port.Peer is not { } peer || grid != null && (port.Grid.Owner != grid || port.Tile != tile))
                continue;

            foreach (var candidate in docks.GetNodes(port))
            {
                if (candidate is not CableNode node || node.Deleting || source != null && node.Owner != source)
                    continue;

                if (refresh)
                {
                    groups.QueueReflood(node);
                    count++;
                    continue;
                }

                foreach (var remote in docks.GetConnections(port, node))
                {
                    if (!node.ReachableNodes.Contains(remote) || target != null && remote.Owner != target ||
                        source == null && grid == null && port.Grid.Owner.CompareTo(peer.Grid.Owner) > 0)
                        continue;

                    shell.WriteLine(LocalizationManager.GetString("cmd-docknetwork-link", ("network", node.NodeGroupID.ToString()),
                        ("from", _entities.GetNetEntity(node.Owner).ToString()), ("to", _entities.GetNetEntity(remote.Owner).ToString()),
                        ("grid", _entities.GetNetEntity(port.Grid.Owner).ToString()), ("peer", _entities.GetNetEntity(peer.Grid.Owner).ToString())));
                    count++;
                }
            }
        }

        shell.WriteLine(LocalizationManager.GetString(refresh ? "cmd-docknetwork-queued" : "cmd-docknetwork-total", ("count", count)));
    }

    private bool TryEntity(string value, out EntityUid? uid)
    {
        uid = null;
        return NetEntity.TryParse(value, out var net) && _entities.TryGetEntity(net, out uid);
    }
}
