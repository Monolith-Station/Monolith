using Content.Client._Mono.Shipyard;
using Content.Client._Mono.Shipyard.UI; // Mono
using Content.Client._NF.Shipyard.UI;
using Content.Shared.Containers.ItemSlots;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Shipyard.BUI;
using Content.Shared._NF.Shipyard.Events;
using static Robust.Client.UserInterface.Controls.BaseButton;

namespace Content.Client._NF.Shipyard.BUI;

public sealed class ShipyardConsoleBoundUserInterface : BoundUserInterface
{
    private ShipyardConsoleMenu? _menu;
    private ShipyardRulesPopup? _rulesWindow;
    // Mono Start
    private ShipyardDockPickerWindow? _dockPicker;
    private NetEntity? _preferredDock;
    private uint _dockRequestId;
    // Mono End
    [Dependency] private ShipyardPreviewSystem _preview = default!;
    public int Balance { get; private set; }

    public int? ShipSellValue { get; private set; }

    public ShipyardConsoleBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();
        _menu = new ShipyardConsoleMenu(this);
        // Disable the NFSD popup for now.
        // var rules = new FormattedMessage();
        // _rulesWindow = new ShipyardRulesPopup(this);
        _menu.OpenCentered();
        // if (ShipyardConsoleUiKey.Security == (ShipyardConsoleUiKey) UiKey)
        // {
        //     rules.AddText(Loc.GetString($"shipyard-rules-default1"));
        //     rules.PushNewline();
        //     rules.AddText(Loc.GetString($"shipyard-rules-default2"));
        //     _rulesWindow.ShipRules.SetMessage(rules);
        //     _rulesWindow.OpenCentered();
        // }
        _menu.OnClose += Close;
        _menu.OnOrderApproved += ApproveOrder;
        _menu.OnSellShip += SellShip;
        _menu.OnRepair += quote => SendMessage(new ShipyardRepairMessage { Quote = quote });
        _menu.OnUnassignDeed += UnassignDeed;
        _menu.OnRenameShip += RenameShip;
        _menu.TargetIdButton.OnPressed += _ => SendMessage(new ItemSlotButtonPressedEvent("ShipyardConsole-targetId"));
        _menu.OnPreviewShip += PreviewShip;
        _menu.OnPickDock += OpenDockPicker; // Mono
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is ShipyardRepairMessage { Quote: { } quote })
            _menu?.ShowRepairQuote(quote);
        // Mono Start
        if (message is ShipyardDockPickerSnapshot snapshot && snapshot.RequestId == _dockRequestId &&
            _dockPicker is { IsOpen: true } picker)
            SetPreferredDock(picker.ShowDocks(snapshot.Grids, _preferredDock));
        // Mono End
    }

    // Mono Start
    private void OpenDockPicker()
    {
        if (_dockPicker is { IsOpen: true })
        {
            _dockPicker.MoveToFront();
            return;
        }

        if (_dockPicker == null)
        {
            _dockPicker = new ShipyardDockPickerWindow();
            _dockPicker.OnSelected += SetPreferredDock;
        }

        _dockPicker.ShowLoading(_preferredDock != null);
        _dockPicker.OpenCentered();
        SendMessage(new ShipyardDockPickerRequest(++_dockRequestId));
    }

    private void SetPreferredDock(ShipyardDockChoice? choice)
    {
        _preferredDock = choice?.Dock;
        _menu?.ShowPreferredDock(choice?.Number, choice?.Label);
    }
    // Mono End

    private void Populate(List<string> availablePrototypes, List<string> unavailablePrototypes, bool freeListings, bool validId)
    {
        if (_menu == null)
            return;

        _menu.PopulateProducts(availablePrototypes, unavailablePrototypes, freeListings, validId);
        _menu.PopulateCategories(availablePrototypes, unavailablePrototypes);
        _menu.PopulateClasses(availablePrototypes, unavailablePrototypes);
        _menu.PopulateEngines(availablePrototypes, unavailablePrototypes);
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);

        if (state is not ShipyardConsoleInterfaceState cState)
            return;

        Balance = cState.Balance;
        ShipSellValue = cState.ShipSellValue;
        var castState = (ShipyardConsoleInterfaceState) state;
        Populate(castState.ShipyardPrototypes.available, castState.ShipyardPrototypes.unavailable, castState.FreeListings, castState.IsTargetIdPresent);
        _menu?.UpdateState(castState);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (!disposing) return;

        _dockPicker?.Dispose(); // Mono
        _menu?.Dispose();
    }

    private void ApproveOrder(ButtonEventArgs args)
    {
        if (args.Button.Parent?.Parent?.Parent is not VesselRow row || row.Vessel == null) // Mono - another .parent? - this is really fucking stupid
        {
            return;
        }

        var vesselId = row.Vessel.ID;
        // Mono Start
        SendMessage(new ShipyardConsolePurchaseMessage(vesselId)
        {
            PreferredDock = _preferredDock,
        });
        // Mono End
    }

    private void SellShip(ButtonEventArgs args)
    {
        //reserved for a sanity check, but im not sure what since we check all the important stuffs on server already
        SendMessage(new ShipyardConsoleSellMessage { ExpectedPayout = ShipSellValue ?? 0 });
    }

    private void UnassignDeed(ButtonEventArgs args)
    {
        SendMessage(new ShipyardConsoleUnassignDeedMessage());
    }

    private void RenameShip(string newName)
    {
        SendMessage(new ShipyardConsoleRenameMessage(newName));
    }

    private void PreviewShip(ButtonEventArgs args)
    {
        if (args.Button.Parent?.Parent?.Parent is not VesselRow row || row.Vessel == null) // Mono - another .parent? - this is really fucking stupid
        {
            return;
        }

        if (_preview.TryPreviewGrid(row.Vessel))
            SendMessage(new ShipyardConsolePreviewMessage());
    }
}
