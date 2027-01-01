using Content.Client._Mono.Shipyard.UI;
using Content.Shared.Administration;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Client.UserInterface;
using Robust.Shared.Console;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Shipyard;
[AnyCommand]
public sealed partial class UnitRefCommand : LocalizedCommands
{
    [Dependency] private IUserInterfaceManager _ui = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public override string Command => "unitref";

    public override string Description => Loc.GetString("unitref-command-description");

    public override string Help => Loc.GetString("unitref-command-help", ("command", Command));

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length > 1 || args.Length == 1 && !_prototypes.HasIndex<VesselPrototype>(args[0]))
        {
            shell.WriteError(Help);
            return;
        }

        _ui.GetUIController<VesselReferenceUIController>().Open(args.Length == 0 ? null : args[0]);
    }
}
