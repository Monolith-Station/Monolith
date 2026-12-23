cmd-safetybox-database-error = Database error running {$command}. Check the admin logs.
cmd-safetybox-withdrawn = Withdrawn
cmd-safetybox-none = none
cmd-safetybox-row = {$id} | slot {$slot} | {$proto} | {$state} | items: {$items} | label: {$label}

cmd-listsafetyboxes-desc = List one account's safety deposit boxes across character slots, newest first.
cmd-listsafetyboxes-help = {$command} <local username or user GUID> [cursor]
    Run the "Next page" command for older boxes. Use inspectsafetybox with the full box GUID for details.
cmd-listsafetyboxes-hint-owner = Local username or user GUID
cmd-listsafetyboxes-hint-cursor = Cursor from the previous page
cmd-listsafetyboxes-invalid-cursor = Copy the positive whole number from "Next page" or skip the cursor.
cmd-listsafetyboxes-unknown-player = No local match for that username. Try the player's GUID.
cmd-listsafetyboxes-empty = No boxes on this page.
cmd-listsafetyboxes-header = Safety deposit boxes for {$owner}:
cmd-listsafetyboxes-next = Next page: {$command} {$owner} {$cursor}

cmd-inspectsafetybox-desc = Show a safety deposit box's recorded owner, status, item count and dates.
cmd-inspectsafetybox-help = {$command} <full box GUID from listsafetyboxes>
cmd-inspectsafetybox-hint-id = Full box GUID
cmd-inspectsafetybox-not-found = No box with that ID.
cmd-inspectsafetybox-result =
    {$box}
    Owner: {$owner} | Name at purchase: {$name}
    Purchased: {$purchased} | Last withdrawn: {$withdrawn} | Withdrawal round: {$round}

cmd-cleanstalesafetyboxes-desc = Delete empty safety deposit boxes withdrawn more than the specified number of days ago.
cmd-cleanstalesafetyboxes-help = {$command} <days>
    Example: {$command} 7 deletes empty boxes withdrawn more than 7 days ago.
cmd-cleanstalesafetyboxes-hint-days = Days (e.g. 7)
cmd-cleanstalesafetyboxes-invalid-days = Days must be a positive integer.
cmd-cleanstalesafetyboxes-searching = Looking for empty boxes withdrawn more than {$days} days ago.
cmd-cleanstalesafetyboxes-deleted = Stale boxes deleted: {$count}.
