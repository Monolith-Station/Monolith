using Content.Server._Mono.Administration.Commands;
using Content.Server.Administration;
using Content.Shared.Administration;

namespace Content.Server._NF.Bank.Commands;

/// <summary>
/// Command that allows administrators to check a player's bank balance using their username.
/// </summary>
[AdminCommand(AdminFlags.Admin)]
public sealed partial class CheckBankBalance : BankAdminCommand
{
    public override string Command => "checkbalance";
    protected override ActionKind Action => ActionKind.LegacyCheck;
}
