using Content.Server.Administration;
using Content.Server.Administration.Managers;
using Content.Server.EUI;
using Content.Shared._Mono.Administration;
using Content.Shared.Administration;
using Content.Shared.Eui;
using Robust.Shared.Console;

namespace Content.Server._Mono.Administration;

[AdminCommand(AdminFlags.Ban)]
public sealed partial class AutoModCommand : LocalizedCommands
{
    public override string Command => "automod";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player is { } player && IoCManager.Resolve<IAdminManager>().HasAdminFlag(player, AdminFlags.Ban))
            IoCManager.Resolve<EuiManager>().OpenEui(new AutoModEui(), player);
    }
}

public sealed partial class AutoModEui : BaseEui
{
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IEntityManager _entities = default!;

    private string? _error;

    public AutoModEui()
    {
        IoCManager.InjectDependencies(this);
    }

    public override void Opened()
    {
        _admins.OnPermsChanged += OnPermsChanged;
        _entities.System<AutoModSystem>().RulesChanged += OnRulesChanged;
        StateDirty();
    }

    public override void Closed()
    {
        _admins.OnPermsChanged -= OnPermsChanged;
        _entities.System<AutoModSystem>().RulesChanged -= OnRulesChanged;
    }

    private void OnRulesChanged()
    {
        _error = "automod-stale";
        StateDirty();
    }

    private void OnPermsChanged(AdminPermsChangedEventArgs args)
    {
        if (args.Player == Player && !_admins.HasAdminFlag(Player, AdminFlags.Ban))
            Close();
    }

    public override EuiStateBase GetNewState() => _admins.HasAdminFlag(Player, AdminFlags.Ban)
        ? _entities.System<AutoModSystem>().State(_error)
        : new AutoModState();

    public override void HandleMessage(EuiMessageBase msg)
    {
        if (!_admins.HasAdminFlag(Player, AdminFlags.Ban))
        {
            Close();
            return;
        }

        if (msg is not AutoModEdit edit)
        {
            base.HandleMessage(msg);
            return;
        }

        _error = _entities.System<AutoModSystem>().Edit(Player, edit);
        StateDirty();
    }
}
