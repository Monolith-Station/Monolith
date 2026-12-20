using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Content.Server._NF.Bank;
using Content.Server.Administration;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Server.Database;
using Content.Server.Preferences.Managers;
using Content.Shared.Administration;
using Content.Shared.Database;
using Robust.Shared.Console;
using Robust.Shared.Enums;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Server._Mono.Administration.Commands;

[AdminCommand(AdminFlags.Admin)]
public sealed partial class BankInspectCommand : BankAdminCommand
{
    public override string Command => "bankinspect";
    protected override ActionKind Action => ActionKind.Inspect;
}

[AdminCommand(AdminFlags.Admin)]
public sealed partial class BankCreditCommand : BankAdminCommand
{
    public override string Command => "bankcredit";
    protected override ActionKind Action => ActionKind.Credit;
}

[AdminCommand(AdminFlags.Admin)]
public sealed partial class BankDebitCommand : BankAdminCommand
{
    public override string Command => "bankdebit";
    protected override ActionKind Action => ActionKind.Debit;
}

public abstract partial class BankAdminCommand : LocalizedCommands
{
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IAdminLogManager _logs = default!;
    [Dependency] private ISharedPlayerManager _players = default!;
    [Dependency] private IServerPreferencesManager _preferences = default!;
    [Dependency] private IEntitySystemManager _systems = default!;

    protected enum ActionKind { Inspect, Credit, Debit, LegacyBank, LegacyCheck }
    protected abstract ActionKind Action { get; }

    private sealed class Request
    {
        public Guid? Owner;
        public int? Slot;
        public int Delta;
        public string? Reason;
    }

    private record struct Result(string Outcome, string Message, bool Error = true);

    private bool Allowed(IConsoleShell shell)
    {
        if (shell.Player is not { } actor)
            return shell.IsServer && shell.IsLocal;

        return _players.TryGetSessionById(actor.UserId, out var current) && current == actor &&
               _admins.HasAdminFlag(actor, AdminFlags.Admin);
    }

    public sealed override async void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        var request = new Request();
        using var revoked = new CancellationTokenSource();
        var player = shell.Player;
        void PermissionsChanged(AdminPermsChangedEventArgs ev)
        {
            if (ev.Player == player && !Allowed(shell))
                revoked.Cancel();
        }

        void StatusChanged(object? sender, SessionStatusEventArgs ev)
        {
            if (ev.Session == player && ev.NewStatus == SessionStatus.Disconnected)
                revoked.Cancel();
        }

        Result result;
        _admins.OnPermsChanged += PermissionsChanged;
        _players.PlayerStatusChanged += StatusChanged;
        try
        {
            result = Allowed(shell)
                ? await RunAsync(shell, request, args, revoked.Token)
                : new Result("permission denied", string.Empty);
        }
        catch (OperationCanceledException) when (revoked.IsCancellationRequested || !Allowed(shell))
        {
            result = new Result("authorization revoked", string.Empty);
        }
        catch (Exception ex)
        {
            result = new Result($"error ({ex.GetType().Name})", Loc.GetString("cmd-bank-error"));
        }
        finally
        {
            _admins.OnPermsChanged -= PermissionsChanged;
            _players.PlayerStatusChanged -= StatusChanged;
        }

        var reply = !revoked.IsCancellationRequested && Allowed(shell);
        var actor = (object?) player ?? "server console";
        var target = request.Owner?.ToString() ?? "unresolved";
        if (request.Slot != null)
            target += $" slot {request.Slot}";
        var outcome = reply ? result.Outcome : $"{result.Outcome}; reply withheld";
        var delta = request.Delta;
        if (delta != 0)
        {
            var reason = request.Reason ?? "not supplied";
            _logs.Add(LogType.AdminCommands, LogImpact.High,
                $"{actor:actor} ran {Command:command} on {target:target}, delta {delta}, reason {reason}: {outcome:outcome}");
        }
        else
        {
            _logs.Add(LogType.AdminCommands, LogImpact.Low,
                $"{actor:actor} ran {Command:command} on {target:target}: {outcome:outcome}");
        }

        if (!reply)
            return;
        if (result.Error)
            shell.WriteError(result.Message);
        else
            shell.WriteLine(result.Message);
    }

    private Result? Parse(Request request, string[] args)
    {
        if (args.Length is < 1 or > 35 || args[0].Length > 64 || string.IsNullOrWhiteSpace(args[0]) ||
            args[0].Any(UnsafeCharacter) || args.Any(a => a.Length > 160) ||
            Action == ActionKind.LegacyCheck && args.Length != 1 || Action == ActionKind.Inspect && args.Length > 2)
            return new Result("invalid arguments", Help);

        if (Guid.TryParse(args[0], out var id))
        {
            if (id == Guid.Empty)
                return new Result("invalid account ID", Loc.GetString("cmd-bank-not-found"));
            request.Owner = id;
        }

        var legacy = Action is ActionKind.LegacyBank or ActionKind.LegacyCheck;

        if (!legacy && (Action != ActionKind.Inspect || args.Length == 2))
        {
            if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var slot))
                return new Result("invalid slot", Loc.GetString("cmd-bank-invalid-slot"));
            request.Slot = slot;
        }

        if (Action is ActionKind.Credit or ActionKind.Debit or ActionKind.LegacyBank)
        {
            var index = legacy ? 1 : 2;
            if (args.Length <= index)
                return new Result("missing amount", Help);
            if (!int.TryParse(args[index], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var amount) ||
                amount == int.MinValue || !legacy && amount <= 0)
                return new Result("invalid amount", Loc.GetString("cmd-bank-invalid-amount"));

            request.Delta = Action == ActionKind.Debit ? -amount : amount;
            if (amount != 0)
            {
                var reason = string.Join(' ', args, index + 1, args.Length - index - 1).Trim();
                if (reason.Length is < 1 or > 160 || reason.Any(UnsafeCharacter))
                    return new Result("invalid reason", Loc.GetString("cmd-bank-invalid-reason"));
                request.Reason = reason;
            }
            else if (args.Length != 2)
                return new Result("invalid arguments", Help);
        }

        return null;
    }

    private Result? MatchLegacyCharacter(Request request, string target)
    {
        foreach (var session in _players.Sessions)
        {
            if (!_preferences.TryGetCachedPreferences(session.UserId, out var prefs))
                continue;

            foreach (var (index, character) in prefs.Characters)
            {
                if (!character.Name.Equals(target, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (request.Slot != null)
                {
                    request.Owner = null;
                    request.Slot = null;
                    return new Result("ambiguous character", Loc.GetString("cmd-bank-ambiguous-owner"));
                }

                request.Owner = session.UserId.UserId;
                request.Slot = index;
            }
        }

        return null;
    }

    private async Task<Result> RunAsync(IConsoleShell shell, Request request, string[] args, CancellationToken cancel)
    {
        if (Parse(request, args) is { } error)
            return error;

        if (request.Owner == null)
        {
            var target = args[0].Trim();
            var matches = await _db.FindBankOwnersAsync(target, cancel);
            cancel.ThrowIfCancellationRequested();
            if (!Allowed(shell))
                throw new OperationCanceledException();
            if (matches.Count > 1)
                return new Result("ambiguous username", Loc.GetString("cmd-bank-ambiguous-owner"));
            if (matches.Count == 1)
                request.Owner = matches[0];

            foreach (var session in _players.Sessions)
            {
                if (!session.Name.Equals(target, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (request.Owner != null && request.Owner != session.UserId.UserId)
                {
                    request.Owner = null;
                    return new Result("ambiguous username", Loc.GetString("cmd-bank-ambiguous-owner"));
                }

                request.Owner = session.UserId.UserId;
            }

            if (request.Owner == null && Action is ActionKind.LegacyBank or ActionKind.LegacyCheck &&
                MatchLegacyCharacter(request, target) is { } ambiguous)
                return ambiguous;
        }

        if (request.Owner is not { } owner || owner == Guid.Empty)
            return new Result("unknown account", Loc.GetString("cmd-bank-not-found"));

        var profiles = await _db.GetBankProfilesAsync(owner, request.Slot, cancel);
        cancel.ThrowIfCancellationRequested();
        if (!Allowed(shell))
            throw new OperationCanceledException();
        if (profiles.Count == 0)
            return new Result("no matching profile", Loc.GetString("cmd-bank-not-found"));

        if (Action == ActionKind.Inspect)
            return Inspect(owner, profiles);

        var bank = _systems.GetEntitySystem<BankSystem>();
        if (request.Delta == 0)
        {
            var id = new NetUserId(owner);
            var selected = request.Slot ?? _preferences.GetPreferencesOrNull(id)?.SelectedCharacterIndex;
            var profile = profiles.Find(p => selected.HasValue ? p.Slot == selected : p.Selected);
            if (profile == null)
                return new Result("no selected profile", Loc.GetString("cmd-bank-not-found"));
            request.Slot = profile.Slot;
            var balance = profile.Balance;
            if (_players.TryGetSessionById(id, out var session) &&
                _preferences.GetPreferencesOrNull(id)?.SelectedCharacterIndex == profile.Slot &&
                bank.TryGetBalance(session, out var current))
                balance = current;
            return new Result("balance checked", Loc.GetString("cmd-bank-balance",
                ("owner", owner.ToString()), ("slot", profile.Slot), ("balance", balance)), false);
        }

        if (profiles.Count != 1)
            return new Result("ambiguous profile", Loc.GetString("cmd-bank-ambiguous-profile"));

        var row = profiles[0];
        request.Slot = row.Slot;
        var status = await bank.AdjustBankBalanceAsync(row, request.Delta, cancel);
        if (status is BankAdjustmentResult.Applied or BankAdjustmentResult.AppliedSyncFailed)
        {
            var after = checked(row.Balance + request.Delta);
            var applied = $"applied ({row.Balance} to {after})";
            if (status == BankAdjustmentResult.AppliedSyncFailed)
                return new Result($"{applied}; notification failed", Loc.GetString("cmd-bank-sync-failed"));

            return new Result(applied, Loc.GetString("cmd-bank-applied",
                ("owner", owner.ToString()), ("slot", row.Slot), ("before", row.Balance), ("after", after)), false);
        }

        return status switch
        {
            BankAdjustmentResult.Conflict => new Result("conflict", Loc.GetString("cmd-bank-conflict")),
            BankAdjustmentResult.InsufficientFunds => new Result("insufficient funds",
                Loc.GetString("cmd-bank-insufficient")),
            BankAdjustmentResult.Overflow => new Result("overflow", Loc.GetString("cmd-bank-overflow")),
            BankAdjustmentResult.DepositsDisabled => new Result("deposits disabled", Loc.GetString("cmd-bank-disabled")),
            BankAdjustmentResult.Ironman => new Result("withdrawal blocked", Loc.GetString("cmd-bank-ironman")),
            _ => new Result("unavailable", Loc.GetString("cmd-bank-unavailable")),
        };
    }

    private static bool UnsafeCharacter(char c) => char.GetUnicodeCategory(c) is UnicodeCategory.Control or
        UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    private Result Inspect(Guid owner, List<BankProfile> profiles)
    {
        var output = new StringBuilder(Loc.GetString("cmd-bankinspect-header", ("owner", owner.ToString())));
        foreach (var profile in profiles.Take(BankProfile.ListLimit))
        {
            output.AppendLine().Append(Loc.GetString("cmd-bankinspect-row",
                ("slot", profile.Slot),
                ("name", string.Concat(profile.Name.Where(c => !UnsafeCharacter(c)))),
                ("balance", profile.Balance),
                ("selected", profile.Selected ? Loc.GetString("cmd-bankinspect-selected") : string.Empty),
                ("blocked", profile.Ironman ? Loc.GetString("cmd-bankinspect-ironman") : string.Empty)));
        }
        if (profiles.Count > BankProfile.ListLimit)
            output.AppendLine().Append(Loc.GetString("cmd-bankinspect-limit", ("limit", BankProfile.ListLimit)));
        return new Result("inspected", output.ToString(), false);
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        if (!Allowed(shell))
            return CompletionResult.Empty;

        var hint = (args.Length, Action) switch
        {
            (1, _) => "cmd-bank-hint-owner",
            (2, ActionKind.LegacyBank) => "cmd-bank-hint-signed",
            (2, not ActionKind.LegacyCheck) => "cmd-bank-hint-slot",
            (3, ActionKind.Credit or ActionKind.Debit) => "cmd-bank-hint-amount",
            (3, ActionKind.LegacyBank) or (4, ActionKind.Credit or ActionKind.Debit) => "cmd-bank-hint-reason",
            _ => null,
        };
        return hint == null ? CompletionResult.Empty : CompletionResult.FromHint(Loc.GetString(hint));
    }
}
