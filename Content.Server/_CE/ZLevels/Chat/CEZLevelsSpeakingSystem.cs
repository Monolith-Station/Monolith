/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Numerics;
using Content.Server.Chat.Systems;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
// Mono Start
using Content.Shared.Examine;
using Content.Shared.Ghost;
using Content.Shared.Maps;
// Mono End
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._CE.ZLevels.Chat;

public sealed partial class CEZLevelsSpeakingSystem : EntitySystem
{
    // Mono Start
    [Dependency] private CESharedZLevelsSystem _zLevel = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private ExamineSystemShared _examine = default!;

    private const float HearingRange = ChatSystem.WhisperMuffledRange;
    private const float OpeningRange = HearingRange / 2f;

    internal record struct VoiceSource(MapCoordinates Coordinates, EntityUid Map, EntityUid? Below, EntityUid? Above);

    internal VoiceSource GetVoiceSource(Entity<TransformComponent> speaker)
    {
        if (speaker.Comp.MapUid is not { } map || !HasComp<CEZLevelViewerComponent>(speaker))
            return default;

        return new VoiceSource(
            _transform.GetMapCoordinates(speaker.Comp),
            map,
            _zLevel.TryMapDown(map, out var below) ? below.Owner : null,
            _zLevel.TryMapUp(map, out var above) ? above.Owner : null);
    }

    internal bool TryGetRecipient(in VoiceSource source, Entity<TransformComponent> listener, out ChatSystem.ICChatRecipientData data)
    {
        data = default;
        if (listener.Comp.MapUid is not { } map || (map != source.Below && map != source.Above))
            return false;

        var fromAbove = map == source.Below;
        var upperMap = fromAbove ? source.Map : map;
        var target = _transform.GetMapCoordinates(listener.Comp);
        if (Vector2.DistanceSquared(source.Coordinates.Position, target.Position) >= HearingRange * HearingRange ||
            !TryComp<MapGridComponent>(upperMap, out var grid))
            return false;

        var distance = GetOpeningDistance((upperMap, grid), source.Coordinates, target);
        if (distance >= HearingRange)
            return false;

        data = new ChatSystem.ICChatRecipientData(distance, HasComp<GhostHearingComponent>(listener))
        {
            VoiceFrom = fromAbove ? "ce-zlevel-voice-from-up" : "ce-zlevel-voice-from-down",
        };
        return true;
    }

    private float GetOpeningDistance(Entity<MapGridComponent> upper, MapCoordinates source, MapCoordinates target)
    {
        var radius = new Vector2(OpeningRange);
        var min = _maps.WorldToTile(upper.Owner, upper.Comp, Vector2.Max(source.Position, target.Position) - radius);
        var max = _maps.WorldToTile(upper.Owner, upper.Comp, Vector2.Min(source.Position, target.Position) + radius);
        var best = HearingRange;
        for (var x = min.X; x <= max.X; x++)
        {
            for (var y = min.Y; y <= max.Y; y++)
            {
                var indices = new Vector2i(x, y);
                if (_maps.TryGetTile(upper.Comp, indices, out var tile) && !tile.IsEmpty &&
                    _tiles[tile.TypeId] is not ContentTileDefinition { Transparent: true, MapAtmosphere: true })
                    continue;

                var center = _maps.GridTileToWorldPos(upper.Owner, upper.Comp, indices);
                var toOpening = Vector2.Distance(source.Position, center);
                var fromOpening = Vector2.Distance(target.Position, center);
                if (toOpening > OpeningRange || fromOpening > OpeningRange || toOpening + fromOpening >= best)
                    continue;

                if (!_maps.TryFindGridAt(upper.Owner, center, out var grid, out _) || grid != upper.Owner ||
                    !_examine.InRangeUnOccluded(source, new MapCoordinates(center, source.MapId), OpeningRange, null, ignoreInsideBlocker: false) ||
                    !_examine.InRangeUnOccluded(target, new MapCoordinates(center, target.MapId), OpeningRange, null, ignoreInsideBlocker: false))
                    continue;

                best = toOpening + fromOpening;
            }
        }

        return best;
    }
    // Mono End
}
