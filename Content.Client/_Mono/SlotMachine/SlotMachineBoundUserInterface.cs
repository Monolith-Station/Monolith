using Content.Shared._Mono.SlotMachine;
using Content.Shared.Containers.ItemSlots;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface;

namespace Content.Client._Mono.SlotMachine;

public sealed class SlotMachineBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private SlotMachineWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<SlotMachineWindow>();
        _window.Configure(EntMan.GetComponent<SlotMachineComponent>(Owner), EntMan.System<SpriteSystem>());
        _window.OnSpin += (bet, revision) => SendMessage(new SlotMachineSpinMessage(bet, revision));
        _window.OnCash += eject => SendMessage(new ItemSlotButtonPressedEvent(SlotMachineComponent.CashSlot, eject, !eject));
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        if (state is SlotMachineState slots)
            _window?.UpdateState(slots);
    }
}
