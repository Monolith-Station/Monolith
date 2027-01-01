using Content.Shared._Mono.Hangars;
using Content.Shared.Maps;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controllers;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Map;

namespace Content.Client._Mono.Hangars;

public sealed partial class HangarTilePreviewController : UIController
{
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;

    private TileSpawnWindow? _window;

    public override void Initialize()
    {
        UIManager.WindowRoot.OnChildAdded += OnWindowAdded;
        UIManager.WindowRoot.OnChildRemoved += OnWindowRemoved;
    }

    private void OnWindowAdded(Control control)
    {
        if (control is not TileSpawnWindow window)
            return;

        _window = window;
        window.SearchBar.OnTextChanged += OnSearch;
        window.ClearButton.OnPressed += OnClear;
        UpdatePreview();
    }

    private void OnWindowRemoved(Control control)
    {
        if (control is not TileSpawnWindow window || window != _window)
            return;

        window.SearchBar.OnTextChanged -= OnSearch;
        window.ClearButton.OnPressed -= OnClear;
        _window = null;
    }

    private void OnSearch(LineEdit.LineEditEventArgs args) => UpdatePreview();
    private void OnClear(BaseButton.ButtonEventArgs args) => UpdatePreview();

    private void UpdatePreview()
    {
        if (_window == null || !_tiles.TryGetDefinition(HangarDeckSystem.DeckTileId, out var tile) ||
            tile is not ContentTileDefinition { UnderlaySprite: { } preview, Sprite: { } atlas })
            return;

        var name = Loc.GetString(tile.Name);
        var blank = _resources.GetResource<TextureResource>(atlas).Texture;
        foreach (var item in _window.TileList)
        {
            if (item.Icon != blank || item.Text != name)
                continue;

            var texture = _resources.GetResource<TextureResource>(preview).Texture;
            item.Icon = texture;
            item.IconRegion = new UIBox2(0, 0, texture.Width / tile.Variants, texture.Height);
            break;
        }
    }
}
