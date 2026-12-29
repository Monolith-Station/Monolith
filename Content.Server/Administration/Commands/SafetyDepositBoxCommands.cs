using Content.Server._Mono.Administration.Commands; // Mono
using Content.Shared.Administration;
using Content.Shared.Database; // Mono
using Robust.Shared.Console;

namespace Content.Server.Administration.Commands;

// Mono
[AdminCommand(AdminFlags.Admin)]
public sealed partial class CleanStaleSafetyDepositBoxesCommand : SafetyDepositBoxCommand
{
    public override string Command => "cleanstalesafetyboxes";
    protected override LogImpact Impact => LogImpact.High;

    public override async void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 1)
        {
            Reply(shell, Help, "invalid arguments", error: true);
            return;
        }

        if (!int.TryParse(args[0], out var days) || days <= 0)
        {
            Reply(shell, Loc.GetString("cmd-cleanstalesafetyboxes-invalid-days"), "invalid days", error: true);
            return;
        }

        shell.WriteLine(Loc.GetString("cmd-cleanstalesafetyboxes-searching", ("days", days)));

        int count;
        try
        {
            count = await Db.DeleteStaleSafetyDepositBoxes(days);
        }
        catch (Exception ex)
        {
            DatabaseError(shell, $"days {days}", ex);
            return;
        }

        Reply(shell, Loc.GetString("cmd-cleanstalesafetyboxes-deleted", ("count", count)),
            $"days {days}: deleted {count}");
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args) => args.Length == 1
        ? CompletionResult.FromHint(Loc.GetString("cmd-cleanstalesafetyboxes-hint-days"))
        : CompletionResult.Empty;
}
