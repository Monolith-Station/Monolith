using Content.Shared.Chemistry.Reagent;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Plumbing.UI;

internal sealed class PlumbingReagentSearch(IPrototypeManager prototypes)
{
    private List<ReagentPrototype> _matches = new();

    public void Update(ItemList list, string filter)
    {
        list.Clear();
        list.Visible = false;
        filter = filter.Trim();
        if (filter.Length == 0)
            return;

        _matches.Clear();
        foreach (var reagent in prototypes.EnumeratePrototypes<ReagentPrototype>())
        {
            if (reagent.ID.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                reagent.LocalizedName.Contains(filter, StringComparison.OrdinalIgnoreCase))
                _matches.Add(reagent);
        }

        _matches.Sort((a, b) => a.ID.Length.CompareTo(b.ID.Length));
        for (var i = 0; i < Math.Min(24, _matches.Count); i++)
        {
            var reagent = _matches[i];
            list.AddItem(reagent.LocalizedName, metadata: reagent.ID);
        }
        list.Visible = list.Count > 0;
    }
}
