using Content.Shared.SprayPainter;
using Content.Shared.SprayPainter.Components;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace Content.Client.SprayPainter.UI;

public sealed class SprayPainterBoundUserInterface : BoundUserInterface
{
    [ViewVariables]
    private SprayPainterWindow? _window;

    public SprayPainterBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    // Mono
    protected override void Open()
    {
        base.Open();

        _window = this.CreateWindow<SprayPainterWindow>();

        _window.OnSpritePicked = OnSpritePicked;
        _window.OnColorPicked = OnColorPicked;
        _window.Decals.Changed += SendPredictedMessage;
        _window.Finishes.Changed += SendPredictedMessage;

        if (EntMan.TryGetComponent(Owner, out SprayPainterComponent? comp))
        {
            Refresh(comp);
            _window.RestoreTab(comp);
        }
    }

    // Mono
    public void Refresh(SprayPainterComponent painter, bool reload = false)
    {
        _window?.Populate(EntMan.System<SprayPainterSystem>().Entries, painter, reload);
    }

    // Mono Start
    private void OnSpritePicked(ItemList.ItemListSelectedEventArgs args)
    {
        SendPredictedMessage(new SprayPainterSpritePickedMessage(args.ItemIndex));
    }

    private void OnColorPicked(ItemList.ItemListSelectedEventArgs args)
    {
        var key = _window?.IndexToColorKey(args.ItemIndex);
        SendPredictedMessage(new SprayPainterColorPickedMessage(key));
    }
    // Mono End
}
