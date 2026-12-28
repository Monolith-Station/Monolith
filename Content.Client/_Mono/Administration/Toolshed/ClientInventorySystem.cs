using Content.Shared._Mono.Administration.Toolshed;
using Content.Shared.Inventory;
using Robust.Shared.Player;

namespace Content.Client.Inventory;

public sealed partial class InventorySlotsComponent
{
    internal bool AddedByToolshed;
}

public sealed partial class ClientInventorySystem
{
    private void InitializeToolshedSlots()
    {
        SubscribeLocalEvent<ToolshedInventorySlotsComponent, ComponentStartup>((uid, _, _) => EnsureToolshedSlots(uid));
        SubscribeLocalEvent<ToolshedInventorySlotsComponent, ComponentShutdown>((uid, _, _) => RemoveToolshedSlots(uid));
        SubscribeLocalEvent<InventoryComponent, ComponentStartup>((uid, _, _) =>
        {
            if (HasComp<ToolshedInventorySlotsComponent>(uid))
                EnsureToolshedSlots(uid);
        });
    }

    private void EnsureToolshedSlots(EntityUid uid)
    {
        if (HasComp<InventorySlotsComponent>(uid) || !TryComp<InventoryComponent>(uid, out var inventory))
            return;

        var slots = AddComp<InventorySlotsComponent>(uid);
        slots.AddedByToolshed = true;
        if (uid == _playerManager.LocalEntity)
            OnPlayerAttached(uid, slots, new LocalPlayerAttachedEvent(uid));
        else
        {
            foreach (var slot in inventory.Slots)
                TryAddSlotDef(uid, slots, slot);
        }
    }

    private void RemoveToolshedSlots(EntityUid uid)
    {
        if (TerminatingOrDeleted(uid) || !TryComp<InventorySlotsComponent>(uid, out var slots) || !slots.AddedByToolshed)
            return;

        if (uid == _playerManager.LocalEntity)
            OnUnlinkInventory?.Invoke();
        RemComp<InventorySlotsComponent>(uid);
    }
}
