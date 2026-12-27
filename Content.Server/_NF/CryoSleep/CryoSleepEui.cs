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

    public CryoSleepEui(EntityUid body, EntityUid cryopod, CryoSleepSystem cryoSys,
        SectorCharacterCustodySystem custody, bool bed = false)
    {
        _body = body;
        _cryopod = cryopod;
        _cryoSystem = cryoSys;
        _custody = custody;
        _bed = bed;
    }

    public override void Opened() => StateDirty();

    public override EuiStateBase GetNewState()
    {
        var block = _custody.GetPopupSleepBlock(_cryopod, _body, Player, _bed);
        return new CryoSleepState(block == null, _bed, _bed || _custody.ShowSleepStatus(_cryopod) ? block : null);
    }

    public override void HandleMessage(EuiMessageBase msg)
    {
        base.HandleMessage(msg);

        if (msg is not AcceptCryoChoiceMessage choice)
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
