# Mono Toolshed

Adapted from [Starlight](https://github.com/ss14Starlight/space-station-14). See [notices and revisions](../../../../LICENSES/Starlight-Toolshed.txt). #3572 restored #3186 after #3571. #3567 added separate commands. #3591 replaced the original client queue, and #4111 replaced individual sign commands with `killsign:set`, `list` and `rm`.

## Examples

Replace `123` with a storage entity ID, `456` with a mob ID and `789` with a solution container ID. Each line is a separate pipeline.

```text
ent 123 box2iconstructor:new box2iconstructor:add 0 0 3 3 storage:reshape
ent 456 polymorph:proto Mouse
ent 456 polymorph:begin polymorph:setproto MobMouse polymorph:setduration 30 polymorph:applyget vv:rsave Prototype
ent 789 solution:create "extra" 30 solution:adjreagent Water 5
ent 789 solution:delete "extra"
```

## Command differences

- Use `polymorph:proto` in place of bare `polymorph`. Toolshed cannot mix a default implementation and subcommands. `unpolymorph` is unchanged.
- Layouts and custom polymorphs travel in the pipe, not on the target. Keep `box2iconstructor:new` through `storage:reshape` or `clean` in one pipeline. Use `polymorph:begin` through `apply`, `applyget` or `finish` the same way. `addaction` snapshots the current settings without ending the pipeline.
- Grid coordinates are inclusive, not width and height. Reshaping drops the contents. `solution:create` accepts an optional capacity because Monolith has no `solution:adjcapacity`. Both operations require Debug.
- `container`, `mobthreshold`, `globalsound`, `killsign`, `npc`, `faction` and `polymorph` require Fun. Damage transfer needs a positive Dead threshold on both forms. `globalsound:play` uses the existing admin sound volume adjustment.
- Custom forms require Fun and Spawn to apply or grant. Copying is limited to Monolith's default language and grammar components. Effects require TimedDespawn. Reversion on deletion is opt-in. Deleting a carrier restores the original at the form's position on a live map or grid, not during map teardown.
- `npc:sethtn` and `npc:setenabled` are piped commands. Bare `npc` still opens the Debug panel. Enabling requires a task and no controlling player. `faction` updates relationships through the NPC faction system.
- `mind` keeps the existing Debug requirement. The new takeover operations also require Fun, and wipes also require Admin. `job:set` and `job:delset` require Admin, like role changes. `jobs` still manages station slots.

Wipe-and-control commands reject the player's own observer before detaching their mind. Mind logs retain the previous user, mind, body and visit target. Other administrative changes and inspection requests use AdminCommands. Bulk logs detail up to four successes and four failures per command, with totals when more targets were processed. Client requests record dispatch, not client confirmation.

## Client boundaries

All three command families below require VarEdit, including self-refresh. There is no client-to-server control endpoint.

- `fixinput` asks the attached player's client to refresh its existing input context. It cannot specify a context or key binding. The receiver ignores a stale target.
- `ccomp:ensure InventorySlots` uses a replicated marker on an entity with an inventory. Clients populate slots from that inventory. `ccomp:rm InventorySlots` only removes slots supplied by the marker. Normal entity visibility, reconnect and removal apply. There is no replay queue, forced removal of native components, general component selection, or `ccomp:write`. #3648's arbitrary path writer and the unreferenced grayscale shader were not imported.
- `vv:open` opens the existing inspector for the invoking admin only, by entity, not by path. `read`, `rsave` and `rsaveraw` select only Name, Description, Prototype, Paused, LocalPosition or LocalRotation. `write` and `owrite` accept plain text or a string variable for Name or Description through the server metadata system. No arbitrary paths, object assignment, reflection or client field writes are supported.
