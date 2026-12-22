using System.Globalization;
using System.Linq;
using System.Text;
using Content.Server.Administration;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Server.Database;
using Content.Shared.Administration;
using Content.Shared.Database;
using Robust.Shared.Console;

namespace Content.Server._Mono.Administration.Commands;

public abstract partial class SafetyDepositBoxCommand : LocalizedCommands
{
    [Dependency] protected IServerDbManager Db = default!;
    [Dependency] private IAdminLogManager _logs = default!;
    [Dependency] private IAdminManager _admins = default!;

    protected virtual LogImpact Impact => LogImpact.Low;

    protected void Reply(IConsoleShell shell, string message, string outcome, bool error = false)
    {
        var canReply = shell.Player is not { } player || _admins.HasAdminFlag(player, AdminFlags.Admin);
        if (!canReply)
            outcome += "; reply withheld (no longer admin)";

        var actor = (object?) shell.Player ?? "server console";
        _logs.Add(LogType.AdminCommands, Impact, $"{actor:actor} ran {Command:command}: {outcome:outcome}");

        if (!canReply)
            return;

        if (error)
            shell.WriteError(message);
        else
            shell.WriteLine(message);
    }

    protected void DatabaseError(IConsoleShell shell, string target, Exception exception)
    {
        Reply(shell, Loc.GetString("cmd-safetybox-database-error", ("command", Command)),
            $"{target}: failed ({exception.GetType().Name})", error: true);
    }

    protected static string SingleLine(string value)
    {
        return string.Concat(value.Where(c => char.GetUnicodeCategory(c) is not
            (UnicodeCategory.Control or UnicodeCategory.Format or
             UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)));
    }

    protected string FormatBox(SafetyDepositBoxSummary box)
    {
        var state = box.LastWithdrawn == null
            ? Loc.GetString("safety-deposit-console-box-deposited")
            : Loc.GetString("cmd-safetybox-withdrawn");

        var label = string.IsNullOrWhiteSpace(box.Nickname)
            ? Loc.GetString("cmd-safetybox-none")
            : SingleLine(box.Nickname);

        return Loc.GetString("cmd-safetybox-row",
            ("id", box.BoxId.ToString()),
            ("slot", box.CharacterIndex),
            ("proto", SingleLine(box.ProtoId)),
            ("state", state),
            ("items", box.ItemCount),
            ("label", label));
    }
}

[AdminCommand(AdminFlags.Admin)]
public sealed partial class ListSafetyDepositBoxesCommand : SafetyDepositBoxCommand
{
    public override string Command => "listsafetyboxes";

    public override async void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length is < 1 or > 2 || args[0].Length > 64 || string.IsNullOrWhiteSpace(args[0]))
        {
            Reply(shell, Help, "invalid arguments", error: true);
            return;
        }

        var byId = Guid.TryParse(args[0], out var ownerId);
        if (byId && ownerId == Guid.Empty)
        {
            Reply(shell, Help, "invalid owner ID", error: true);
            return;
        }

        int? beforeId = null;
        if (args.Length == 2)
        {
            if (args[1].Length > 10 ||
                !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var cursor) ||
                cursor <= 0)
            {
                Reply(shell, Loc.GetString("cmd-listsafetyboxes-invalid-cursor"), "invalid cursor", error: true);
                return;
            }

            beforeId = cursor;
        }

        var target = "local username lookup";
        List<SafetyDepositBoxSummary> boxes;
        try
        {
            if (!byId)
            {
                var player = await Db.GetPlayerRecordByUserName(args[0]);
                if (player == null)
                {
                    Reply(shell, Loc.GetString("cmd-listsafetyboxes-unknown-player"),
                        "local player not found", error: true);
                    return;
                }

                ownerId = player.UserId.UserId;
            }

            target = $"owner {ownerId}";
            boxes = await Db.GetPlayerSafetyDepositBoxSummaries(ownerId, beforeId);
        }
        catch (Exception ex)
        {
            DatabaseError(shell, target, ex);
            return;
        }

        if (boxes.Count == 0)
        {
            Reply(shell, Loc.GetString("cmd-listsafetyboxes-empty"), $"{target}: no matches");
            return;
        }

        var owner = ownerId.ToString();
        var count = Math.Min(boxes.Count, SafetyDepositBoxSummary.PageSize);
        var output = new StringBuilder(Loc.GetString("cmd-listsafetyboxes-header", ("owner", owner)));
        for (var i = 0; i < count; i++)
            output.AppendLine().Append(FormatBox(boxes[i]));

        if (boxes.Count > count)
        {
            output.AppendLine().Append(Loc.GetString("cmd-listsafetyboxes-next",
                ("command", Command),
                ("owner", owner),
                ("cursor", boxes[count - 1].Id.ToString(CultureInfo.InvariantCulture))));
        }

        Reply(shell, output.ToString(), $"{target}: {count} on page");
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args) => args.Length switch
    {
        1 => CompletionResult.FromHint(Loc.GetString("cmd-listsafetyboxes-hint-owner")),
        2 => CompletionResult.FromHint(Loc.GetString("cmd-listsafetyboxes-hint-cursor")),
        _ => CompletionResult.Empty,
    };
}

[AdminCommand(AdminFlags.Admin)]
public sealed partial class InspectSafetyDepositBoxCommand : SafetyDepositBoxCommand
{
    public override string Command => "inspectsafetybox";

    public override async void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 1 || args[0].Length > 64 || !Guid.TryParse(args[0], out var boxId) || boxId == Guid.Empty)
        {
            Reply(shell, Help, "invalid box ID", error: true);
            return;
        }

        SafetyDepositBoxSummary? box;
        try
        {
            box = await Db.GetSafetyDepositBoxSummary(boxId);
        }
        catch (Exception ex)
        {
            DatabaseError(shell, $"box {boxId}", ex);
            return;
        }

        if (box == null)
        {
            Reply(shell, Loc.GetString("cmd-inspectsafetybox-not-found"), $"box {boxId}: not found", error: true);
            return;
        }

        var none = Loc.GetString("cmd-safetybox-none");
        var message = Loc.GetString("cmd-inspectsafetybox-result",
            ("box", FormatBox(box)),
            ("owner", box.OwnerUserId.ToString()),
            ("name", SingleLine(box.OwnerName)),
            ("purchased", box.PurchaseDate.ToString("u", CultureInfo.InvariantCulture)),
            ("withdrawn", box.LastWithdrawn?.ToString("u", CultureInfo.InvariantCulture) ?? none),
            ("round", box.LastWithdrawnRoundId?.ToString(CultureInfo.InvariantCulture) ?? none));
        Reply(shell, message, $"box {boxId}: found");
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args) => args.Length == 1
        ? CompletionResult.FromHint(Loc.GetString("cmd-inspectsafetybox-hint-id"))
        : CompletionResult.Empty;
}
