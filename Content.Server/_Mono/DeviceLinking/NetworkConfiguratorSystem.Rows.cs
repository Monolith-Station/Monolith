using System.Linq;
using Content.Shared.Access.Components;
using Content.Shared.DeviceLinking;
using Content.Shared.DeviceNetwork;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.Hands.EntitySystems;
using Robust.Shared.Map.Components;

namespace Content.Server.DeviceNetwork.Systems;

public sealed partial class NetworkConfiguratorSystem
{
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedHandsSystem _hands = default!;

    private void SetRowCounts(EntityUid tool, EntityUid source, EntityUid sink, DeviceLinkUserInterfaceState state)
    {
        var limit = Comp<NetworkConfiguratorComponent>(tool).RowLinkLimit;
        if (limit < 2 || !Transform(sink).Anchored)
            return;

        state.RowCount = FindRow(source, sink, false, limit);
        state.ColumnCount = FindRow(source, sink, true, limit);
    }

    private int FindRow(EntityUid source, EntityUid sink, bool column, int limit, List<EntityUid>? receivers = null)
    {
        var xform = Transform(sink);
        if (!xform.Anchored || xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var map) ||
            Prototype(sink) is not { } prototype)
            return 0;

        var origin = _maps.TileIndicesFor(grid, map, xform.Coordinates);
        var axis = column ? new Vector2i(0, 1) : new Vector2i(1, 0);
        var count = 1;
        receivers?.Add(sink);
        for (var sign = -1; sign <= 1; sign += 2)
        {
            var step = axis * sign;
            for (var cell = origin + step; count < limit; cell += step)
            {
                var anchored = _maps.GetAnchoredEntities((grid, map), cell);
                EntityUid? next = null;
                while (anchored.MoveNext(out var uid))
                {
                    if (uid == source || Prototype(uid.Value) != prototype || !HasComp<DeviceLinkSinkComponent>(uid))
                        continue;

                    next = uid;
                    break;
                }

                if (next == null)
                    break;

                receivers?.Add(next.Value);
                count++;
            }
        }

        return count;
    }

    private void OnLinkRow(EntityUid uid, NetworkConfiguratorComponent tool, LinkRowMessage args)
    {
        var user = args.Actor;
        if (args.UiKey is not NetworkConfiguratorUiKey.Link || !_uiSystem.IsUiOpen(uid, NetworkConfiguratorUiKey.Link, user) ||
            !tool.LinkModeActive || tool.ActiveDeviceLink is not { } first || tool.DeviceLinkTarget is not { } second ||
            args.Count < 2 || args.Count > tool.RowLinkLimit || !_hands.IsHolding(user, uid) ||
            TerminatingOrDeleted(first) || TerminatingOrDeleted(second) || !_interactionSystem.InRangeUnobstructed(user, second))
            return;

        var (source, sink) = HasComp<DeviceLinkSourceComponent>(first) && HasComp<DeviceLinkSinkComponent>(second)
            ? (first, second) : (second, first);
        if (!TryComp<DeviceLinkSourceComponent>(source, out var output) || !TryComp<DeviceLinkSinkComponent>(sink, out var input) ||
            !AccessCheck(source, user, tool) || !AccessCheck(sink, user, tool))
            return;

        var receivers = new List<EntityUid>(args.Count);
        var template = _deviceLinkSystem.GetLinks(source, sink, output);
        if (args.Defaults != (template.Count == 0) || FindRow(source, sink, args.Column, tool.RowLinkLimit, receivers) != args.Count)
        {
            _popupSystem.PopupCursor(Loc.GetString("link-row-changed"), user);
            UpdateLinkUiState(uid, source, sink, output, input);
            return;
        }

        var links = args.Defaults
            ? _deviceLinkSystem.GetDefaults(_deviceLinkSystem.GetSourcePorts(source, output))
            : template.Select(pair => (source: pair.source.Id, sink: pair.sink.Id)).ToList();
        var ports = _deviceLinkSystem.GetSinkPorts(sink, input);
        links.RemoveAll(pair => !ports.Exists(port => port.ID == pair.sink));
        if (links.Count == 0)
            return;

        var origin = _transform.GetMapCoordinates(source);
        var added = 0;
        var existing = 0;
        foreach (var receiver in receivers)
        {
            if (!TryComp<DeviceLinkSinkComponent>(receiver, out var target) || !Transform(receiver).Anchored ||
                !origin.InRange(_transform.GetMapCoordinates(receiver), output.Range) ||
                TryComp<AccessReaderComponent>(receiver, out var reader) && !_accessSystem.IsAllowed(user, receiver, reader))
                continue;

            var wired = _deviceLinkSystem.GetLinks(source, receiver, output);
            var changed = false;
            var complete = true;
            foreach (var (from, to) in links)
            {
                if (wired.Contains((from, to)))
                    continue;

                if (_deviceLinkSystem.TryAddLink(user, (source, output), (receiver, target), from, to))
                    changed = true;
                else
                    complete = false;
            }

            if (complete && changed)
                added++;
            else if (complete)
                existing++;
        }

        _popupSystem.PopupCursor(Loc.GetString("link-row-result", ("added", added), ("existing", existing),
            ("skipped", receivers.Count - added - existing)), user);
        UpdateLinkUiState(uid, source, sink, output, input);
    }
}
