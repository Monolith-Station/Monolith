using Content.Server._Mono.Sector.Persistence;
using Content.Server.EUI;
using Content.Shared._NF.CryoSleep;
using Content.Shared.Eui;

namespace Content.Server._NF.CryoSleep;

public sealed class CryoSleepEui : BaseEui
{
    private readonly CryoSleepSystem _cryoSystem;
    private readonly EntityUid _body;
    private readonly EntityUid _cryopod;
    private SectorCharacterCustodySystem _custody;
    private bool _bed;
    private string? _sleepBlock = "strategic-sleep-block-berth";

    public CryoSleepEui(EntityUid body, EntityUid cryopod, CryoSleepSystem cryoSys,
        SectorCharacterCustodySystem custody, bool bed = false)
    {
        _body = body;
        _cryopod = cryopod;
        _cryoSystem = cryoSys;
        _custody = custody;
        _bed = bed;
    }

    public override async void Opened()
    {
        _sleepBlock = await _custody.GetPopupSleepBlock(_cryopod, _body, Player, _bed);
        if (!IsShutDown)
            StateDirty();
    }

    public override EuiStateBase GetNewState()
    {
        return new CryoSleepState(_sleepBlock == null, _bed, _bed || _custody.ShowSleepStatus(_cryopod) ? _sleepBlock : null);
    }

    public override void HandleMessage(EuiMessageBase msg)
    {
        base.HandleMessage(msg);

        if (msg is not AcceptCryoChoiceMessage choice || choice.Button == AcceptCryoUiButton.Persist && _sleepBlock != null)
            return;

        Close();
        if (Player.AttachedEntity != _body)
            return;

        if (choice.Button == AcceptCryoUiButton.Persist)
        {
            _custody.StoreFromPopup(_cryopod, _body, Player, _bed);
            return;
        }

        if (_bed || !_cryoSystem.ContainsBody(_cryopod, _body))
            return;

        if (choice.Button == AcceptCryoUiButton.Accept)
            _cryoSystem.CryoStoreBody(_body, _cryopod);
        else if (choice.Button == AcceptCryoUiButton.Deny)
            _cryoSystem.EjectBody(_cryopod, body: _body);
    }
}
