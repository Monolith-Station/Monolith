using Content.Server._NF.Bank;
using Content.Shared._Mono.Testhost;
using Content.Shared._Mono.Traits.Physical;
using Content.Shared.Administration;
using Content.Shared.GameTicking;
using Robust.Shared.Console;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Server._Mono.Testhost;

[AnyCommand]
public sealed class TesthostCommand : LocalizedEntityCommands
{
    public override string Command => "pzntest";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player is not { } player)
            shell.WriteError(Loc.GetString("shell-cannot-run-command-from-server"));
        else
            EntityManager.System<TesthostSystem>().Open(player, admin: false);
    }
}

public sealed partial class TesthostSystem
{
    [Dependency] private BankSystem _bank = default!;

    private const int Grant = 5_000_000;
    private readonly Dictionary<(NetUserId User, bool Wallet), TimeSpan> _cooldowns = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _cooldowns.Clear());
    }

    private int Remaining(ICommonSession player, bool wallet) => Math.Max(0,
        (int) Math.Ceiling((_cooldowns.GetValueOrDefault((player.UserId, wallet)) - _timing.RealTime).TotalSeconds));

    private bool TryPlayerAction(ICommonSession player, TesthostAction action)
    {
        if (player.AttachedEntity is not { } user || TerminatingOrDeleted(user) || Transform(user).MapID == MapId.Nullspace)
            return false;

        var wallet = action == TesthostAction.Deposit;
        if (Remaining(player, wallet) > 0)
            return false;

        if (wallet)
        {
            if (HasComp<IronmanComponent>(user) || !_bank.TryGetBalance(player, out var balance) ||
                balance > int.MaxValue - Grant || !_bank.TryBankDeposit(user, Grant, tax: false))
                return false;
        }
        else if (TesthostEquipment.Items.TryGetValue(action, out var prototype))
            Spawn(prototype, Transform(user).Coordinates);
        else
            return false;

        _cooldowns[(player.UserId, wallet)] = _timing.RealTime + TimeSpan.FromSeconds(wallet ? 120 : 240);
        return true;
    }
}
