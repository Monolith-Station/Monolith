using Content.Server._Mono.Administration.Commands;
using Content.Server.Administration;
using Content.Shared.Administration;

namespace Content.Server._NF.Commands;

[AdminCommand(AdminFlags.Admin)]
public sealed partial class BankCommand : BankAdminCommand
{
    public override string Command => "bank";
    protected override ActionKind Action => ActionKind.LegacyBank;
}
