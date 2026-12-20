using Content.Client.Gameplay;
using Robust.Client.UserInterface.Controllers;

namespace Content.Client._Mono.Shipyard.UI;

public sealed class VesselReferenceUIController : UIController, IOnStateExited<GameplayState>
{
    private VesselReferenceWindow? _window;
    private VesselReferenceCatalog? _catalog;
    internal VesselReferenceCatalog Catalog => _catalog ??= new VesselReferenceCatalog();

    public void Open(string? vesselId = null)
    {
        if (_window == null || _window.Disposed)
            _window = new VesselReferenceWindow();

        if (!_window.IsOpen)
            _window.OpenCentered();
        else if (vesselId == null)
        {
            _window.Close();
            return;
        }
        else
            _window.MoveToFront();

        _window.SelectVessel(vesselId);
    }

    public void OnStateExited(GameplayState state)
    {
        _window?.Close();
        _window = null;
        _catalog = null;
    }
}
