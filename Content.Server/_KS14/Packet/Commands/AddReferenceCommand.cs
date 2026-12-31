using System.Linq;
using Content.Server._KS14.Packet.Components;
using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Console;

namespace Content.Server._KS14.Packet.Commands;

[AdminCommand(AdminFlags.Debug)]
public sealed partial class AddReferenceCommand : LocalizedCommands
{
    [Dependency] private EntityManager _entMan = default!;

    public override string Command => "addreference";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 2 || !EntityUid.TryParse(args[0], out var uid) ||
            args[1].Length == 0 || !args[1].All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            shell.WriteError(Help);
            return;
        }

        if (!_entMan.HasComponent<PacketNetworkComponent>(uid))
        {
            shell.WriteError(Loc.GetString("cmd-addreference-not-device"));
            return;
        }

        var references = _entMan.EntityQueryEnumerator<PacketReferenceComponent>();
        while (references.MoveNext(out var existing, out var reference))
        {
            if (existing != uid && reference.RefName == args[1])
            {
                shell.WriteError(Loc.GetString("cmd-addreference-duplicate"));
                return;
            }
        }

        _entMan.EnsureComponent<PacketReferenceComponent>(uid).RefName = args[1];
        shell.WriteLine(Loc.GetString("cmd-addreference-success", ("name", args[1]), ("uid", uid.ToString())));
    }
}
