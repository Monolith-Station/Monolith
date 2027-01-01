using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Console;

namespace Content.Server._Mono.Sector.Persistence;

[AdminCommand(AdminFlags.Server)]
public sealed partial class SectorPoiWipeCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;

    public string Command => "strategic_wipe";
    public string Description => Loc.GetString("strategic-wipe-description");
    public string Help => Loc.GetString("strategic-wipe-help");

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 1 || string.IsNullOrWhiteSpace(args[0]))
        {
            shell.WriteError(Help);
            return;
        }

        _entities.System<SectorPoiPersistenceSystem>().Wipe(shell, args[0]);
    }
}

[AdminCommand(AdminFlags.Server)]
public sealed partial class SectorPoiWipeAllCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;

    public string Command => "strategic_wipe_all";
    public string Description => Loc.GetString("strategic-wipe-all-description");
    public string Help => Command;

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 0)
        {
            shell.WriteError(Help);
            return;
        }

        _entities.System<SectorPoiPersistenceSystem>().Wipe(shell, null);
    }
}
