using Content.Client.Gameplay;
using Content.Client.Shuttles.UI;
using Content.Client.UserInterface.Systems.Actions;
using Content.Shared.Input;
using Robust.Client.Input;
using Robust.Client.UserInterface.Controllers;
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;

namespace Content.Client._Mono.FireControl.UI;

public sealed partial class FireControlUIController : UIController, IOnStateChanged<GameplayState>
{
    [Dependency] private IInputManager _input = default!;

    internal BoundKeyFunction[] GroupKeys { get; } = ContentKeyFunctions.GetHotbarBoundKeys();
    private Dictionary<NetEntity, HashSet<NetEntity>?[]> _consoleGroups = new();

    public void OnStateEntered(GameplayState state)
    {
        var builder = CommandBinds.Builder;
        for (var i = 0; i < GroupKeys.Length; i++)
        {
            var slot = i;
            builder.BindBefore(GroupKeys[slot], new PointerInputCmdHandler(
                (in PointerInputCmdHandler.PointerInputCmdArgs args) => HandleHotbar(slot, args.State),
                ignoreUp: false, outsidePrediction: true), typeof(ActionUIController));
        }

        builder.Register<FireControlUIController>();
    }

    public void OnStateExited(GameplayState state)
    {
        CommandBinds.Unregister<FireControlUIController>();
        _consoleGroups.Clear();
    }

    internal HashSet<NetEntity>?[] GetGroups(NetEntity console)
    {
        if (!_consoleGroups.TryGetValue(console, out var groups))
            _consoleGroups[console] = groups = new HashSet<NetEntity>?[GroupKeys.Length];

        return groups;
    }

    private bool HandleHotbar(int slot, BoundKeyState state)
    {
        var windows = UIManager.WindowRoot;
        for (var i = windows.ChildCount - 1; i >= 0; i--)
        {
            var front = windows.GetChild(i);
            if (!front.Visible)
                continue;

            var weapons = front switch
            {
                FireControlWindow gunnery => gunnery.Weapons,
                ShuttleConsoleWindow shuttle => shuttle.GunneryWeapons,
                _ => null,
            };
            if (weapons is not { VisibleInTree: true })
                return false;

            if (state == BoundKeyState.Down && UIManager.KeyboardFocused == null)
                weapons.ActivateGroup(slot, IsSaveShortcut(GroupKeys[slot]));

            return true;
        }

        return false;
    }

    private bool IsSaveShortcut(BoundKeyFunction key)
    {
        if (!_input.IsKeyDown(Keyboard.Key.Control))
            return false;

        foreach (var binding in _input.GetKeyBindings(key))
        {
            if (binding.State == BoundKeyState.Down &&
                (binding.BaseKey == Keyboard.Key.Control || binding.Mod1 == Keyboard.Key.Control ||
                 binding.Mod2 == Keyboard.Key.Control || binding.Mod3 == Keyboard.Key.Control))
                return false;
        }

        return true;
    }
}
