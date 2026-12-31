/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

// Mono Start - eris-webserv/Monolith pzn_planet_redo (912c26b)
using System.Numerics;
using Content.Client._Mono.Crocus;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared.CCVar;
using Content.Shared.Maps;
using Robust.Client.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Utility;

namespace Content.Client._CE.ZLevels.Audio;

public sealed partial class CEZLevelAudioSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private AudioSystem _audioSystem = default!;
    [Dependency] private CrocusAmbienceSystem _crocus = default!;
    [Dependency] private CESharedZLevelsSystem _zLevels = default!;
    [Dependency] private SharedTransformSystem _xformSys = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;
    [Dependency] private EntityQuery<PhysicsComponent> _physicsQuery = default!;
    [Dependency] private EntityQuery<MapGridComponent> _gridQuery = default!;
    [Dependency] private EntityQuery<CEZMapComponent> _levelQuery = default!;
    [Dependency] private EntityQuery<CEZTransitMapComponent> _transitQuery = default!;

    private record struct AudioLevel(Entity<CEZMapComponent> Anchor, int TopDepth, float Altitude);

    private float _perLevelAttenuationDb;
    private float _floorOcclusion;

    public override void Initialize()
    {
        base.Initialize();

        _audioSystem.ProcessStreamOverride += ProcessStreamZAware;
        Subs.CVar(_cfg, CCVars.CEZLevelsAudioPerLevelAttenuation, value =>
            _perLevelAttenuationDb = float.IsFinite(value) && value >= 0f
                ? value
                : CCVars.CEZLevelsAudioPerLevelAttenuation.DefaultValue, true);
        Subs.CVar(_cfg, CCVars.CEZLevelsAudioFloorOcclusion, value =>
            _floorOcclusion = float.IsFinite(value) && value >= 0f
                ? value
                : CCVars.CEZLevelsAudioFloorOcclusion.DefaultValue, true);
    }

    public override void Shutdown()
    {
        _audioSystem.ProcessStreamOverride -= ProcessStreamZAware;
        base.Shutdown();
    }

    // This replaces Robust's stream processor; keep same-map behavior in sync with it.
    private void ProcessStreamZAware(
        EntityUid entity,
        AudioComponent component,
        TransformComponent xform,
        MapCoordinates listener)
    {
        if (!component.Started)
        {
            component.Started = true;
            component.StartPlaying();
        }

        var sameMap = listener.MapId == xform.MapID;
        if (component.Global)
        {
            if (!sameMap && xform.MapID != MapId.Nullspace)
                component.Gain = 0f;
            else
                component.Volume = component.Params.Volume;

            return;
        }

        var listenerLevel = default(AudioLevel);
        var sourceLevel = default(AudioLevel);
        var sourceAbove = false;
        var levelOffset = 0f;
        if (!sameMap)
        {
            if (xform.MapUid is not { } sourceMap || IsClientSide(entity) ||
                (component.Flags & (AudioFlags.GridAudio | AudioFlags.NoOcclusion)) != 0 ||
                !_maps.TryGetMap(listener.MapId, out var listenerMap) ||
                !TryGetAudioLevel(listenerMap.Value, out listenerLevel) ||
                !TryGetAudioLevel(sourceMap, out sourceLevel) ||
                sourceLevel.Anchor.Comp.NetworkUid != listenerLevel.Anchor.Comp.NetworkUid ||
                sourceLevel.Anchor.Comp.Depth > listenerLevel.Anchor.Comp.Depth + 1 ||
                sourceLevel.TopDepth < listenerLevel.TopDepth - CESharedZLevelsSystem.MaxZLevelsBelowRendering)
            {
                component.Gain = 0f;
                return;
            }

            sourceAbove = sourceLevel.Anchor.Comp.Depth > listenerLevel.Anchor.Comp.Depth;
            levelOffset = sourceLevel.Altitude - listenerLevel.Altitude;
        }

        var parent = xform.ParentUid;
        var worldPos = (component.Flags & AudioFlags.GridAudio) != 0
            ? _maps.GetGridPosition(parent)
            : _xformSys.GetWorldPosition(xform);

        var delta = worldPos - listener.Position;
        var distance = delta.Length();
        var range = sameMap ? distance : MathF.Sqrt(delta.LengthSquared() + levelOffset * levelOffset);
        if (_audioSystem.GetAudioDistance(range) > component.MaxDistance)
        {
            component.Gain = 0f;
            return;
        }

        if (distance is > 0f and < 0.01f)
        {
            worldPos = listener.Position;
            delta = default;
            distance = 0f;
        }

        float occlusion;
        if (sameMap)
        {
            occlusion = (component.Flags & AudioFlags.NoOcclusion) != 0
                ? 0f
                : _audioSystem.GetOcclusion(listener, delta, distance, parent);
            component.Volume = component.Params.Volume;
        }
        else
        {
            // Raycasts can't cross maps, so check the floor above the lower side.
            var source = new MapCoordinates(worldPos, xform.MapID);
            var connected = sourceAbove
                ? TryGetDeckOcclusion(listenerLevel.Anchor, sourceLevel.Anchor, listener, source, parent, out occlusion)
                : TryGetDeckOcclusion(sourceLevel.Anchor, listenerLevel.Anchor, source, listener, parent, out occlusion);
            if (!connected)
            {
                component.Gain = 0f;
                return;
            }

            component.Volume = component.Params.Volume - MathF.Abs(levelOffset) * _perLevelAttenuationDb;
        }

        component.Occlusion = occlusion + _crocus.GetShotOcclusion(entity, range);
        component.Position = worldPos;
        if (_physicsQuery.TryComp(parent, out var physics))
            component.Velocity = _physics.GetMapLinearVelocity(parent, physics);
    }

    private bool TryGetAudioLevel(EntityUid map, out AudioLevel level)
    {
        if (_levelQuery.TryComp(map, out var fixedLevel))
        {
            level = new AudioLevel((map, fixedLevel), fixedLevel.Depth, fixedLevel.Depth);
            return fixedLevel.NetworkUid.IsValid();
        }

        level = default;
        if (!_transitQuery.TryComp(map, out var transit) ||
            transit.LowerMap is not { } lowerMap || !_levelQuery.TryComp(lowerMap, out var lower) ||
            !_levelQuery.TryComp(transit.UpperMap, out var upper) ||
            !lower.NetworkUid.IsValid() || lower.NetworkUid != upper.NetworkUid || upper.Depth != lower.Depth + 1)
            return false;

        // Transit PVS follows the anchors. Fade by actual height without a floor-count cutoff.
        level = new AudioLevel((lowerMap, lower), upper.Depth, lower.Depth + _zLevels.GetTransitProgress(transit));
        return true;
    }

    private bool TryGetDeckOcclusion(
        Entity<CEZMapComponent> lower,
        Entity<CEZMapComponent> upper,
        MapCoordinates from,
        MapCoordinates to,
        EntityUid parent,
        out float occlusion)
    {
        occlusion = 0f;
        if (lower.Owner == upper.Owner)
        {
            var half = (to.Position - from.Position) * 0.5f;
            var length = half.Length();
            occlusion = _audioSystem.GetOcclusion(from, half, length, parent) +
                        _audioSystem.GetOcclusion(to, -half, length, parent);
            return true;
        }

        while (lower.Comp.Depth < upper.Comp.Depth)
        {
            if (!_zLevels.TryMapOffset((lower.Owner, lower.Comp), 1, out var deck, out var map) ||
                deck.Comp.Depth != lower.Comp.Depth + 1 || deck.Comp.NetworkUid != upper.Comp.NetworkUid)
                return false;

            if (!TryFindOpening(deck.Owner, from.Position, to.Position, out var crossing))
                occlusion += _floorOcclusion;

            var delta = crossing - from.Position;
            occlusion += _audioSystem.GetOcclusion(from, delta, delta.Length(), parent);
            from = new MapCoordinates(crossing, map.MapId);
            lower = deck;
        }

        if (lower.Owner != upper.Owner)
            return false;

        var remaining = from.Position - to.Position;
        occlusion += _audioSystem.GetOcclusion(to, remaining, remaining.Length(), parent);
        return true;
    }

    private bool TryFindOpening(EntityUid map, Vector2 from, Vector2 to, out Vector2 crossing)
    {
        crossing = (from + to) * 0.5f;
        if (!_gridQuery.TryComp(map, out var grid))
            return false;

        var start = _maps.WorldToTile(map, grid, from);
        var end = _maps.WorldToTile(map, grid, to);
        var line = new GridLineEnumerator(start, end);
        while (line.MoveNext())
        {
            var indices = line.Current;
            if (_maps.TryGetTile(grid, indices, out var tile) && !IsOpening(tile))
                continue;

            var point = indices == start ? from : indices == end ? to : _maps.GridTileToWorldPos(map, grid, indices);
            if (_maps.TryFindGridAt(map, point, out var gridUid, out var overlay) && gridUid != map &&
                _maps.TryGetTileRef(gridUid, overlay, point, out var overTile) && !IsOpening(overTile.Tile))
                continue;

            crossing = point;
            return true;
        }

        return false;
    }

    private bool IsOpening(Tile tile)
    {
        return tile.IsEmpty || _tiles.TryGetDefinition(tile.TypeId, out var definition) &&
            definition is ContentTileDefinition { Transparent: true, MapAtmosphere: true };
    }
}
// Mono End
