using Content.Server.Administration;
using Content.Server.Administration.Managers;
using Content.Server.EUI;
using Content.Shared._Mono.Administration;
using Content.Shared.Administration;
using Content.Shared.Eui;
using Robust.Shared.Console;

namespace Content.Server._Mono.Administration;

[AdminCommand(AdminFlags.Host)]
public sealed partial class ShipBattleCommand : LocalizedCommands
{
    public override string Command => "shipbattle";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player is not { } player)
        {
            shell.WriteError(Loc.GetString("ship-battle-in-game"));
            return;
        }

        IoCManager.Resolve<EuiManager>().OpenEui(new ShipBattleEui(), player);
    }
}

public sealed partial class ShipBattleEui : BaseEui
{
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IEntityManager _entities = default!;

    public ShipBattleEui()
    {
        IoCManager.InjectDependencies(this);
    }

    public override void HandleMessage(EuiMessageBase msg)
    {
        if (!_admins.HasAdminFlag(Player, AdminFlags.Host))
        {
            Close();
            return;
        }

        var battles = _entities.System<ShipBattleSystem>();
        string? error;
        switch (msg)
        {
            case StartShipBattle start:
                error = battles.Start(Player, start);
                break;
            case EndShipBattle:
                error = battles.End(Player);
                break;
            default:
                base.HandleMessage(msg);
                return;
        }

        if (error == null)
            Close();
        else
            SendMessage(new ShipBattleError(error));
    }
}
