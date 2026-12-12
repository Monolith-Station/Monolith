using Content.Server.Administration;
using Content.Server.Database;
using Content.Shared.Administration;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Console;

namespace Content.Server._Mono.Sector.Persistence;

[AdminCommand(AdminFlags.Server)]
public sealed partial class SectorPoiWipeCommand : IConsoleCommand
{
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    public string Command => "strategic_wipe";
    public string Description => "Wipes a strategic POI's persistence data.";
    public string Help => "strategic_wipe <persistenceKey>";

    public async void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length < 1)
        {
            shell.WriteError("Usage: strategic_wipe <persistenceKey>");
            return;
        }

        var serverId = _cfg.GetCVar(CCVars.ServerId);
        var key = args[0];
        var n = await _db.WipeSectorPersistentPoiAsync(serverId, key);
        shell.WriteLine(n > 0
            ? $"Wiped {n} row(s) for key '{key}' on server '{serverId}'."
            : $"No row found for key '{key}' on server '{serverId}'.");
    }
}

[AdminCommand(AdminFlags.Server)]
public sealed partial class SectorPoiWipeAllCommand : IConsoleCommand
{
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    public string Command => "strategic_wipe_all";
    public string Description => "Delete all persistent strategic POI data for this server.";
    public string Help => "strategic_wipe_all";

    public async void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        var serverId = _cfg.GetCVar(CCVars.ServerId);
        var n = await _db.WipeAllSectorPersistentPoiAsync(serverId);
        shell.WriteLine($"Wiped {n} persistent POI row(s) for server '{serverId}'.");
    }
}
