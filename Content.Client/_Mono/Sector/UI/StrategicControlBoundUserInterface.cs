using Content.Client.UserInterface;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.UI;
using Robust.Client.UserInterface;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;

namespace Content.Client._Mono.Sector.UI;

public sealed class StrategicControlBoundUserInterface(EntityUid owner, Enum uiKey)
    : BoundUserInterface(owner, uiKey), IBuiPreTickUpdate
{
    private StrategicControlWindow? _window;
    private StrategicMountWindow? _mounts;
    private StrategicControlSetTradeMessage? _pendingTrade;
    private bool _isOwner;
    private string? _company;

    private StrategicControlSetTradeMessage PendingTrade => _pendingTrade ??= new();

    protected override void Open()
    {
        base.Open();

        _window = this.CreateWindow<StrategicControlWindow>();
        _window.MountButton.OnPressed += _ =>
        {
            if (_mounts == null)
            {
                _mounts = this.CreateDisposableControl<StrategicMountWindow>();
                _mounts.Request += message => SendMessage(message);
            }
            if (!_mounts.IsOpen)
                _mounts.OpenCentered();
            SendMessage(new StrategicMountRequest());
        };
        _window.OnRename += message => SendMessage(message);
        _window.OnBusStopToggled += stop => SendMessage(new StrategicControlToggleBusStopMessage { Expected = stop });
        _window.OnClaim += () => SendMessage(new StrategicControlClaimMessage());
        _window.OnRelinquish += () => SendMessage(new StrategicControlRelinquishMessage());
        _window.OnTransfer += id => SendMessage(new StrategicControlTransferMessage { CompanyId = id });
        _window.OnInterlock += (id, moves) => SendMessage(new StrategicControlInterlockMessage { ChallengeId = id, Moves = moves });
        _window.OnInstall += (kind, count) => SendMessage(new StrategicControlInstallMessage { Kind = kind, ExpectedCount = count });
        _window.OnSound += sound => EntMan.System<SharedAudioSystem>().PlayGlobal(sound, Filter.Local(), false);

        _window.FuelPriceChanged += val => PendingTrade.ResourcePrices[StrategicResource.Fuel] = (int)val;
        _window.AmmoPriceChanged += val => PendingTrade.ResourcePrices[StrategicResource.Munitions] = (int)val;
        _window.PartPriceChanged += val => PendingTrade.ResourcePrices[StrategicResource.Parts] = (int)val;

        _window.TradeTogglesChanged += (buy, sell) =>
        {
            if (buy.HasValue)
                PendingTrade.BuyEnabled = buy;
            if (sell.HasValue)
                PendingTrade.SellEnabled = sell;
        };

        _window.OnShopPrice += message => SendMessage(message);
        _window.OnOrderReplacement += message => SendMessage(message);
        _window.OnShopOfferToggled += (id, enabled) =>
            SendMessage(new StrategicControlSetShopOfferMessage
            {
                OfferId = id,
                Enabled = enabled,
            });

        _window.OnAddDrydockCompany += id =>
            SendMessage(new StrategicControlAddDrydockCompanyMessage { CompanyId = id });

        _window.OnRemoveDrydockCompany += id =>
            SendMessage(new StrategicControlRemoveDrydockCompanyMessage { CompanyId = id });
    }

    void IBuiPreTickUpdate.PreTickUpdate()
    {
        if (_pendingTrade is not { } trade)
            return;

        _pendingTrade = null;
        if (_isOwner)
            SendMessage(trade);
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);

        if (message is StrategicMountLayout layout)
            _mounts?.UpdateLayout(layout);
        if (message is not StrategicControlUpdateMessage s)
            return;

        if (_isOwner != s.IsOwner || _company != s.Owner?.Id)
            _pendingTrade = null;
        if (!s.IsOwner || s.Control != SectorControl.Controlled || s.Relinquishing || _company != s.Owner?.Id)
            _mounts?.Close();
        _company = s.Owner?.Id;

        _isOwner = s.IsOwner;
        _window?.UpdateState(s);
    }
}
