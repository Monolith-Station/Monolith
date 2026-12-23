using Content.Client.Message;
using Content.Shared._Mono.Persistence;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Utility;

namespace Content.Client._Mono.Planets;

public sealed partial class CryopodSpawnClientSystem : EntitySystem
{
    public event Action<CryopodSpawnOption[]>? OptionsReceived;

    public override void Initialize()
    {
        SubscribeNetworkEvent<CryopodSpawnOptions>(message => OptionsReceived?.Invoke(message.Options));
    }

    public void RequestOptions() => RaiseNetworkEvent(new CryopodSpawnOptionsRequest());
    public void RequestSpawn(Guid id) => RaiseNetworkEvent(new CryopodSpawnRequest(id));

    internal void SetIndicator(CryopodSpawnOption[] options, Label label, int? slot)
    {
        var option = Array.Find(options, entry => entry.Slot == slot);
        label.Visible = option != null;
        if (option == null)
            return;

        label.FontColorOverride = option.CanWake ? Color.LimeGreen : Color.OrangeRed;
        label.TooltipSupplier = _ =>
        {
            var tooltip = new Tooltip();
            var message = option.BlockedReason == null
                ? FormattedMessage.FromMarkup(Loc.GetString("cryopod-reservation-available",
                    ("planet", option.Planet), ("job", option.Job)))
                : FormattedMessage.FromUnformatted(option.BlockedReason);
            tooltip.SetMessage(message);
            return tooltip;
        };
    }

    public void AddReservationNotice(BoxContainer container, CryopodSpawnOption option, bool showGear = true)
    {
        var notice = new RichTextLabel();
        if (option.BlockedReason is { } reason)
            notice.SetMarkup(Loc.GetString("cryopod-blocked-notice", ("reason", FormattedMessage.EscapeText(reason))));
        else
            notice.SetMessage(Loc.GetString("cryopod-reservation-record", ("planet", option.Planet)));
        container.AddChild(notice);
        if (!showGear)
            return;

        container.AddChild(new RichTextLabel().SetMarkup(
            Loc.GetString(option.KeepsGear ? "cryopod-reservation-gear-kept" : "cryopod-reservation-gear-reset")));
    }
}
