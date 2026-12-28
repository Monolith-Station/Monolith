cmd-bankinspect-desc = Show a player's bank balances by character slot.
cmd-bankinspect-help = {$command} <username or user GUID> [slot]
    Use a slot number from this list with bankcredit or bankdebit. Slots start at 0.
cmd-bankinspect-header = Bank balances for {$owner}:
cmd-bankinspect-row = Slot {$slot} | {$name} | {$balance} credits{$selected}{$blocked}
cmd-bankinspect-selected = {" "}(selected)
cmd-bankinspect-ironman = {" "}(Ironman)
cmd-bankinspect-limit = Showing the first {$limit} slots. To check another slot, enter its number.
cmd-bankcredit-desc = Add credits to a character's bank account. Doesn't touch savings.
cmd-bankcredit-help = {$command} <username or user GUID> <slot> <amount> <reason>
    Use bankinspect to find the slot. Enter a positive whole number.
cmd-bankdebit-desc = Take credits from a character's bank account. Doesn't touch savings.
cmd-bankdebit-help = {$command} <username or user GUID> <slot> <amount> <reason>
    Use bankinspect to find the slot. Enter a positive whole number.
cmd-bank-desc = Add or remove credits. For a specific slot, use bankinspect, then bankcredit or bankdebit.
cmd-bank-help = {$command} <username, user GUID or cached character> <signed amount> [reason]
    Positive to add, negative to remove, 0 to check the balance. Changes need one matching character and a reason.
cmd-checkbalance-desc = Username or GUID: selected character's balance. Unique cached name: that character's balance. Use bankinspect to pick a slot.
cmd-checkbalance-help = {$command} <username, user GUID or cached character>
cmd-bank-hint-owner = Username or user GUID (unique cached character name for bank and checkbalance only)
cmd-bank-hint-slot = Character slot from bankinspect
cmd-bank-hint-amount = Positive whole number of credits
cmd-bank-hint-signed = Positive to add credits, negative to remove them, 0 to check the balance
cmd-bank-hint-reason = Reason (logged)
cmd-bank-invalid-slot = Use a slot number from bankinspect. It can't be negative.
cmd-bank-invalid-amount = Enter a whole number from 1 to 2147483647. Only bank accepts signed adjustments.
cmd-bank-invalid-reason = Give a reason on one line (1 to 160 characters). It's logged.
cmd-bank-ambiguous-owner = More than one match. Use the account GUID.
cmd-bank-ambiguous-profile = Which character? Use a slot from bankinspect with bankcredit or bankdebit.
cmd-bank-not-found = No such account or character slot.
cmd-bank-unavailable = You can't change this character's bank balance.
cmd-bank-ironman = Ironman blocks withdrawals from this account.
cmd-bank-disabled = Bank deposits are disabled.
cmd-bank-overflow = This credit would exceed the maximum bank balance.
cmd-bank-insufficient = Not enough credits in the bank! Savings don't count.
cmd-bank-conflict = The account is busy or has changed. Run bankinspect before you try again.
cmd-bank-error = Bank request failed! Check the admin logs and the balance before you try again.
cmd-bank-sync-failed = Balance saved, but the player's session didn't refresh. Don't repeat the adjustment!
cmd-bank-balance = {$owner}, slot {$slot}: {$balance} credits.
cmd-bank-applied = {$owner}, slot {$slot}: was {$before}, now {$after} credits.
