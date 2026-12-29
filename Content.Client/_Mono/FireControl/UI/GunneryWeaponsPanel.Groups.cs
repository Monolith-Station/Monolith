using System.Linq;
using Robust.Client.Input;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Input;

namespace Content.Client._Mono.FireControl.UI;

public sealed partial class GunneryWeaponsPanel
{
    [Dependency] private IInputManager _input = default!;

    private HashSet<NetEntity>?[] _groups = [];
    private int? _activeGroup;

    internal void SetupWeaponGroups(NetEntity console)
    {
        var controller = UserInterfaceManager.GetUIController<FireControlUIController>();
        _groups = controller.GetGroups(console);
        for (var i = 0; i < _groups.Length; i++)
        {
            var slot = i;
            var button = new Button
            {
                Text = ((slot + 1) % _groups.Length).ToString(),
                StyleClasses = { "ButtonSquare" },
                HorizontalExpand = true,
                TooltipSupplier = _ => GroupTooltip(slot, controller.GroupKeys[slot]),
            };
            button.OnPressed += _ => ActivateGroup(slot);
            GroupButtons.AddChild(button);
        }

        SaveGroupButton.OnToggled += _ =>
        {
            ClearGroupButton.Pressed = false;
            UpdateGroupButtons();
        };
        ClearGroupButton.OnToggled += _ =>
        {
            SaveGroupButton.Pressed = false;
            UpdateGroupButtons();
        };
        UpdateGroupButtons();
    }

    internal void ActivateGroup(int slot, bool save = false)
    {
        var group = _groups[slot];
        if (SaveGroupButton.Pressed || (save && !ClearGroupButton.Pressed))
        {
            if (_selectedWeapons.Count == 0)
                return;

            _groups[slot] = new HashSet<NetEntity>(_selectedWeapons);
            _activeGroup = slot;
            CancelGroupEdit();
            return;
        }

        if (group == null)
            return;

        if (ClearGroupButton.Pressed)
        {
            _groups[slot] = null;
            if (_activeGroup == slot)
                _activeGroup = null;

            CancelGroupEdit();
            return;
        }

        if (!group.Overlaps(_weaponButtons.Keys))
            return;

        _selectedWeapons.Clear();
        foreach (var weapon in group)
        {
            if (_weaponButtons.ContainsKey(weapon))
                _selectedWeapons.Add(weapon);
        }

        UpdateSelection(slot);
    }

    internal void CancelGroupEdit()
    {
        SaveGroupButton.Pressed = false;
        ClearGroupButton.Pressed = false;
        UpdateGroupButtons();
    }

    private void UpdateGroupButtons()
    {
        var saving = SaveGroupButton.Pressed;
        var clearing = ClearGroupButton.Pressed;
        GroupLabel.Text = Loc.GetString(saving ? "gunnery-group-save-prompt" :
            clearing ? "gunnery-group-clear-prompt" : "gunnery-groups");
        SaveGroupButton.Disabled = _selectedWeapons.Count == 0;
        ClearGroupButton.Disabled = !_groups.Any(group => group != null);

        for (var i = 0; i < _groups.Length; i++)
        {
            var group = _groups[i];
            var button = (Button) GroupButtons.GetChild(i);
            button.Pressed = i == _activeGroup;
            button.Disabled = !saving && (group == null || (!clearing && !group.Overlaps(_weaponButtons.Keys)));
            button.Label.FontColorOverride = button.Pressed ? Color.LimeGreen :
                saving && group != null ? Color.Orange : null;
        }
    }

    private Tooltip GroupTooltip(int slot, BoundKeyFunction key)
    {
        var group = _groups[slot];
        var weapons = group == null ? string.Empty : string.Join("\n", _weapons
            .Where(weapon => group.Contains(weapon.NetEntity))
            .GroupBy(weapon => weapon.Name)
            .Select(guns => Loc.GetString("gunnery-group-weapon", ("count", guns.Count()), ("name", guns.Key))));
        if (weapons.Length == 0)
            weapons = Loc.GetString(group == null ? "gunnery-group-empty" : "gunnery-group-offline");

        return new Tooltip
        {
            Text = Loc.GetString("gunnery-group-tooltip",
                ("key", _input.GetKeyFunctionButtonString(key)),
                ("weapons", weapons)),
        };
    }
}
