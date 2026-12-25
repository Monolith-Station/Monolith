using System.Linq;
using Content.Client.UserInterface.Controls;
using Content.Shared._Mono.Sector.UI;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._Mono.Sector.UI;

public sealed partial class StrategicControlWindow
{
    public event Action<StrategicControlReplacementMessage>? OnOrderReplacement;

    private StrategicReplacementOfferDto[] _replacementOffers = [];
    private uint _replacementRevision;
    private List<(ConfirmButton Button, int Price)> _replacementButtons = new();

    private void UpdateReplacements(StrategicControlUpdateMessage state)
    {
        ReplacementSection.Visible = state.Replacements.Length != 0;
        if (_replacementRevision != state.OwnershipRevision || !_replacementOffers.SequenceEqual(state.Replacements))
        {
            var revision = state.OwnershipRevision;
            _replacementOffers = state.Replacements;
            _replacementRevision = revision;
            ReplacementRows.RemoveAllChildren();
            _replacementButtons.Clear();

            foreach (var offer in state.Replacements)
            {
                var row = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, SeparationOverride = 5 };
                var labels = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, HorizontalExpand = true };
                labels.AddChild(new Label { Text = offer.Name, ClipText = true, ToolTip = offer.Name });
                if (offer.Destination is { } site)
                {
                    var destination = Loc.GetString("strategic-replacement-destination", ("site", site));
                    labels.AddChild(new Label { Text = destination, ClipText = true, ToolTip = destination, StyleClasses = { "LabelSubText" } });
                }
                row.AddChild(labels);

                var button = new ConfirmButton
                {
                    Text = Loc.GetString("strategic-replacement-buy", ("price", offer.Price)),
                    StyleClasses = { "ButtonSquare" },
                    MinWidth = 120,
                };
                button.OnPressed += _ => OnOrderReplacement?.Invoke(new StrategicControlReplacementMessage
                {
                    Target = offer.Target,
                    OfferId = offer.OfferId,
                    Price = offer.Price,
                    OwnershipRevision = revision,
                });
                _replacementButtons.Add((button, offer.Price));
                row.AddChild(button);
                ReplacementRows.AddChild(row);
            }
        }

        foreach (var (button, price) in _replacementButtons)
            button.Disabled = state.BankBalance < price;
    }
}
