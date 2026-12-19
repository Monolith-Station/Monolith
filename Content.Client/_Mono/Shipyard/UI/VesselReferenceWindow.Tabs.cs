using System.Linq;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Shipyard.UI;

public sealed partial class VesselReferenceWindow
{
    private VesselReferenceCatalog.EquipmentCategory? _category;
    private Button? _ammoTab;
    private List<(EntityPrototype Prototype, Button Button)> _catalogRows = new();

    private void BuildTabs()
    {
        var modes = new ButtonGroup();
        VesselsTab.Group = modes;
        VesselsTab.Pressed = true;
        VesselsTab.OnPressed += _ => ShowVessels();
        EquipmentSearch.OnTextChanged += _ => FilterEquipment();
        foreach (var category in _catalog.Categories)
        {
            var tab = new Button
            {
                Text = category.Name,
                ToolTip = category.Name,
                StyleClasses = { "ButtonSquare" },
                HorizontalExpand = true,
                ClipText = true,
                ToggleMode = true,
                Group = modes,
            };
            if (category == _catalog.AmmoCategory)
                _ammoTab = tab;
            tab.OnPressed += _ => ShowCategory(category);
            ModeButtons.AddChild(tab);
        }
    }

    private void ShowVessels()
    {
        if (_category == null)
            return;

        _category = null;
        VesselsTab.Pressed = true;
        SetVesselMode(true);
        DisplaySpecs(LayoutView.Selected >= 0 ? _equipment[LayoutView.Selected].Item.Prototype : null);
    }

    private void SetVesselMode(bool vessels)
    {
        VesselBrowser.Visible = vessels;
        VesselDetails.Visible = vessels;
        LayoutTitle.Visible = vessels;
        LayoutView.Visible = vessels;
        CategoryBrowser.Visible = !vessels;
    }

    private void ShowAmmo(EntityPrototype round)
    {
        if (_ammoTab == null || _catalog.AmmoCategory == null)
            return;

        _ammoTab.Pressed = true;
        ShowCategory(_catalog.AmmoCategory, round);
    }

    private void ShowCategory(VesselReferenceCatalog.EquipmentCategory category, EntityPrototype? selected = null)
    {
        if (_category == category)
            return;

        _category = category;
        SetVesselMode(false);
        EquipmentSearch.Text = selected?.Name ?? string.Empty;
        CatalogRows.RemoveAllChildren();
        _catalogRows.Clear();
        var group = new ButtonGroup();
        foreach (var proto in category.Items)
        {
            var button = EquipmentButton(proto.Name);
            button.Group = group;
            button.Pressed = proto == selected;
            button.OnPressed += _ => DisplaySpecs(proto);
            CatalogRows.AddChild(button);
            _catalogRows.Add((proto, button));
        }
        FilterEquipment();
        if (selected != null)
            DisplaySpecs(selected);
    }

    private void FilterEquipment()
    {
        var filter = EquipmentSearch.Text.Trim();
        CatalogScroll.VScroll = 0;
        var count = 0;
        (EntityPrototype Prototype, Button Button)? first = null;
        var hasSelection = false;
        foreach (var (proto, button) in _catalogRows)
        {
            button.Visible = proto.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                             proto.ID.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                             _catalog.Ammunition.TryGetValue(proto, out var ammo) &&
                             ammo.Weapons.Any(name => name.Contains(filter, StringComparison.OrdinalIgnoreCase));
            if (!button.Visible)
            {
                button.Pressed = false;
                continue;
            }

            first ??= (proto, button);
            hasSelection |= button.Pressed;
            count++;
        }

        EquipmentCount.Text = _loc.GetString("vessel-reference-equipment-results", ("count", count));
        if (hasSelection)
            return;

        if (first is { } match)
            match.Button.Pressed = true;
        DisplaySpecs(first?.Prototype);
    }

    private static Button EquipmentButton(string text)
    {
        return new Button
        {
            Text = text,
            ToolTip = text,
            StyleClasses = { "ButtonSquare" },
            TextAlign = Label.AlignMode.Left,
            ClipText = true,
            ToggleMode = true,
        };
    }
}
