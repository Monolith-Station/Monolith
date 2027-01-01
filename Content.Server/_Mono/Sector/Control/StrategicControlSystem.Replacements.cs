using Content.Server._Mono.Sector.Persistence;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Database;

namespace Content.Server._Mono.Sector.Control;

public sealed partial class StrategicControlSystem
{
    [Dependency] private StrategicReplacementSystem _replacements = default!;

    private void OnOrderReplacement(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlReplacementMessage args)
    {
        var actor = args.Actor;
        if (!TryRequireIdleOwner(ent.Owner, actor, out var grid, out var outpost))
            return;

        var error = "strategic-replacement-unavailable";
        if (args.OwnershipRevision == outpost.OwnershipRevision && args.OfferId is { Length: > 0 and <= 128 } &&
            TryGetEntity(args.Target, out var target))
        {
            error = _replacements.TryOrder(grid, target.Value, Transform(actor).Coordinates, args.OfferId, args.Price, outpost.Balance);
            if (error == null)
            {
                outpost.Balance -= args.Price;
                Dirty(grid, outpost);
                _audit.Add(LogType.Action, LogImpact.High,
                    $"{ToPrettyString(actor)} ordered {args.OfferId} for {ToPrettyString(target.Value)} using {args.Price} from {ToPrettyString(grid)}.");
                _popup.PopupEntity(Loc.GetString("strategic-replacement-delivered"), ent.Owner, actor);
            }
        }

        if (error != null)
            _popup.PopupEntity(Loc.GetString(error), ent.Owner, actor);
        UpdateUi(ent.Owner, actor);
    }
}
