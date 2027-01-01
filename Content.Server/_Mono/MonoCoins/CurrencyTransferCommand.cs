using System.Linq;
using Content.Server.Chat.Managers;
using Content.Shared.Administration;
using Content.Shared.Chat;
using Robust.Server.Player;
using Robust.Shared.Console;
using Robust.Shared.Player;

namespace Content.Server._Mono.MonoCoins;

/// <summary>
/// Player command for transferring MonoCoins to other players.
/// </summary>
[AnyCommand]
public sealed partial class CurrencyTransferCommand : LocalizedCommands
{
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private MonoCoinsManager _coins = default!;
    [Dependency] private IChatManager _chatManager = default!;

    public override string Command => "currency:transfer";
    public override string Description => Loc.GetString("cmd-currency-transfer-desc");
    public override string Help => Loc.GetString("cmd-currency-transfer-help", ("command", Command));

    public override async void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length < 2)
        {
            shell.WriteError(Help);
            return;
        }

        var targetPlayerName = args[0];

        if (!long.TryParse(args[1], out var amount))
        {
            shell.WriteError(Loc.GetString("cmd-currency-transfer-invalid"));
            return;
        }

        if (amount <= 0)
        {
            shell.WriteError(Loc.GetString("cmd-currency-transfer-positive"));
            return;
        }

        // Get the sender (the player executing the command)
        var senderSession = shell.Player as ICommonSession;
        if (senderSession == null)
        {
            shell.WriteError(Loc.GetString("cmd-currency-transfer-player-only"));
            return;
        }

        // Find the target player
        ICommonSession? targetSession = null;
        foreach (var session in _playerManager.Sessions)
        {
            if (session.Name.Equals(targetPlayerName, StringComparison.OrdinalIgnoreCase))
            {
                targetSession = session;
                break;
            }
        }

        if (targetSession == null)
        {
            shell.WriteError(Loc.GetString("cmd-currency-transfer-not-found", ("player", targetPlayerName)));
            return;
        }

        // Prevent self-transfer
        if (senderSession.UserId == targetSession.UserId)
        {
            shell.WriteError(Loc.GetString("cmd-currency-transfer-self"));
            return;
        }

        var senderUserId = senderSession.UserId;
        var targetUserId = targetSession.UserId;

        (long Sender, long Recipient)? result;
        try
        {
            // Perform the transfer (subtract from sender, add to target)
            result = await _coins.TryTransferAsync(senderUserId, targetUserId, amount);
        }
        catch (Exception ex)
        {
            Logger.GetSawmill("monocoins").Error($"Savings transfer failed ({ex.GetType().Name}).");
            if (_playerManager.TryGetSessionById(senderUserId, out var current) && current == senderSession)
                shell.WriteError(Loc.GetString("cmd-currency-transfer-error"));
            return;
        }

        var connected = _playerManager.TryGetSessionById(senderUserId, out var sender) && sender == senderSession;
        if (result is not { } balances)
        {
            if (!connected)
                return;

            var senderBalance = _coins.GetMonoCoinsBalance(senderUserId);
            shell.WriteError(senderBalance is { } balance && balance < amount
                ? Loc.GetString("cmd-currency-transfer-insufficient", ("balance", balance.ToString()), ("amount", amount.ToString()))
                : Loc.GetString("cmd-currency-transfer-rejected"));
            return;
        }

        try
        {
            // Notify both players
            if (connected)
                shell.WriteLine(Loc.GetString("cmd-currency-transfer-sent", ("amount", amount.ToString()),
                    ("player", targetPlayerName), ("balance", balances.Sender.ToString())));

            // Notify the target player via chat
            if (!_playerManager.TryGetSessionById(targetUserId, out var target) || target != targetSession)
                return;

            var notificationMessage = Loc.GetString("cmd-currency-transfer-received", ("amount", amount.ToString()),
                ("player", senderSession.Name), ("balance", balances.Recipient.ToString()));
            _chatManager.ChatMessageToOne(
                ChatChannel.Notifications,
                notificationMessage,
                notificationMessage,
                EntityUid.Invalid,
                false,
                targetSession.Channel);
        }
        catch (Exception ex)
        {
            Logger.GetSawmill("monocoins").Error($"Savings transfer committed but notification failed ({ex.GetType().Name}).");
        }
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        switch (args.Length)
        {
            case 1:
                var playerNames = _playerManager.Sessions.Select(s => s.Name).ToArray();
                return CompletionResult.FromOptions(playerNames);
            case 2:
                return CompletionResult.FromHint(Loc.GetString("cmd-currency-transfer-amount"));
            default:
                return CompletionResult.Empty;
        }
    }
}
