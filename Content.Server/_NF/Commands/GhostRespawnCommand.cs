using Content.Server._Corvax.Respawn;
using Content.Server.GameTicking;
using Content.Server.Mind;
using Content.Shared.Administration;
using Content.Shared.CCVar;
using Content.Shared.Ghost;
using Content.Shared.Mind;
using Content.Shared._NF.CCVar;
using Content.Shared.Roles;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._NF.Commands;

[AnyCommand()]
public sealed partial class GhostRespawnCommand : IConsoleCommand
{
    [Dependency] private IGameTiming _gameTiming = default!;
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IConfigurationManager _configurationManager = default!;
    [Dependency] private IEntitySystemManager _entity = default!;

    public string Command => "ghostrespawn";
    public string Description => Loc.GetString("ghost-respawn-command-desc");
    public string Help => $"{Command}";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (!_configurationManager.GetCVar(NFCCVars.RespawnEnabled))
        {
            shell.WriteLine(Loc.GetString("ghost-respawn-disabled"));
            return;
        }

        if (shell.Player is null)
        {
            shell.WriteLine(Loc.GetString("shell-only-players-can-run-this-command"));
            return;
        }

        if (shell.Player.AttachedEntity is null)
        {
            shell.WriteLine(Loc.GetString("shell-must-be-attached-to-entity"));
            return;
        }

        if (!_entityManager.TryGetComponent<GhostComponent>(shell.Player.AttachedEntity, out var ghost))
        {
            shell.WriteLine(Loc.GetString("ghost-respawn-not-a-ghost"));
            return;
        }

        var respawnResetTime = _entity.GetEntitySystem<RespawnSystem>().GetRespawnTime(shell.Player.UserId);

        if (respawnResetTime is not null)
        {
            if (_gameTiming.CurTime < respawnResetTime.Value)
            {
                var timeLeft = (respawnResetTime.Value - _gameTiming.CurTime).TotalSeconds;
                shell.WriteLine(Loc.GetString("ghost-respawn-cooldown", ("seconds", Math.Ceiling(timeLeft))));
                return;
            }
        }

        var gameTicker = _entityManager.EntitySysManager.GetEntitySystem<GameTicker>();
        gameTicker.Respawn(shell.Player);
    }
}
