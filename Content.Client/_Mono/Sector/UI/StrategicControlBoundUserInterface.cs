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
    private InputCoalescer<float> _fp;
    private InputCoalescer<float> _ap;
    private InputCoalescer<float> _pp;
    private bool _tradeDirty;
    private bool _isOwner;

    private bool _buy;
    private bool _sell;
    private readonly Dictionary<StrategicResource, int> _prices = new()
    {
        { StrategicResource.Fuel, 0 },
        { StrategicResource.Munitions, 0 },
        { StrategicResource.Parts, 0 },
    };

    protected override void Open()
    {
        base.Open();

        _window = this.CreateWindow<StrategicControlWindow>();
        _window.OnClaim += () => SendMessage(new StrategicControlClaimMessage());
        _window.OnRelinquish += () => SendMessage(new StrategicControlRelinquishMessage());
        _window.OnTransfer += id => SendMessage(new StrategicControlTransferMessage { CompanyId = id });
        _window.OnInterlock += (id, moves) => SendMessage(new StrategicControlInterlockMessage { ChallengeId = id, Moves = moves });
        _window.OnInstall += (kind, count) => SendMessage(new StrategicControlInstallMessage { Kind = kind, ExpectedCount = count });
        _window.OnSound += sound => EntMan.System<SharedAudioSystem>().PlayGlobal(sound, Filter.Local(), false);

        _window.FuelPriceChanged += val =>
        {
            _fp.Set(val);
            _tradeDirty = true;
        };
        _window.AmmoPriceChanged += val =>
        {
            _ap.Set(val);
            _tradeDirty = true;
        };
        _window.PartPriceChanged += val =>
        {
            _pp.Set(val);
            _tradeDirty = true;
        };

        _window.TradeTogglesChanged += (buy, sell) =>
        {
            _buy = buy;
            _sell = sell;
            _tradeDirty = true;
        };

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
        if (_fp.CheckIsModified(out var fp))
        {
            _prices[StrategicResource.Fuel] = (int)fp;
            _tradeDirty = true;
        }

        if (_ap.CheckIsModified(out var ap))
        {
            _prices[StrategicResource.Munitions] = (int)ap;
            _tradeDirty = true;
        }

        if (_pp.CheckIsModified(out var pp))
        {
            _prices[StrategicResource.Parts] = (int)pp;
            _tradeDirty = true;
        }

        if (!_tradeDirty)
            return;

        _tradeDirty = false;
        if (!_isOwner)
            return;

        SendMessage(new StrategicControlSetTradeMessage
        {
            BuyEnabled = _buy,
            SellEnabled = _sell,
            ResourcePrices = new Dictionary<StrategicResource, int>(_prices),
        });
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);

        if (message is not StrategicControlUpdateMessage s)
            return;

        if (!_isOwner && s.IsOwner)
        {
            _prices[StrategicResource.Fuel] = s.ResourcePrices.GetValueOrDefault(StrategicResource.Fuel);
            _prices[StrategicResource.Munitions] = s.ResourcePrices.GetValueOrDefault(StrategicResource.Munitions);
            _prices[StrategicResource.Parts] = s.ResourcePrices.GetValueOrDefault(StrategicResource.Parts);

            _buy = s.BuyEnabled;
            _sell = s.SellEnabled;
        }

        _isOwner = s.IsOwner;
        _window?.UpdateState(s);
    }
}
