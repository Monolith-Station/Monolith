using Content.Server.Administration.Logs;
using Content.Shared.Database;
using Robust.Shared.Map;
using Robust.Shared.Placement;
using Robust.Shared.Player;

namespace Content.Server.Placement;

public sealed partial class PlacementLoggerSystem : EntitySystem
{
    [Dependency] private IAdminLogManager _adminLogger = default!;
    [Dependency] private ITileDefinitionManager _tileDefinitionManager = default!;
    [Dependency] private ISharedPlayerManager _player = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlacementEntityEvent>(OnEntityPlacement);
        SubscribeLocalEvent<PlacementTileEvent>(OnTilePlacement);
    }

    private void OnEntityPlacement(PlacementEntityEvent ev)
    {
        _player.TryGetSessionById(ev.PlacerNetUserId, out var actor);
        var actorEntity = actor?.AttachedEntity;

        var logType = ev.PlacementEventAction switch
        {
            PlacementEventAction.Create => LogType.EntitySpawn,
            PlacementEventAction.Erase => LogType.EntityDelete,
            _ => LogType.Action
        };

        // Mono Start
        var action = ev.PlacementEventAction.ToString().ToLowerInvariant();
        foreach (var (entity, coordinates) in ev.Entities)
        {
            if (actorEntity != null)
                _adminLogger.Add(logType, LogImpact.High,
                    $"{ToPrettyString(actorEntity.Value):actor} used placement system to {action} {ToPrettyString(entity):subject} at {coordinates}");
            else if (actor != null)
                _adminLogger.Add(logType, LogImpact.High,
                    $"{actor:actor} used placement system to {action} {ToPrettyString(entity):subject} at {coordinates}");
            else
                _adminLogger.Add(logType, LogImpact.High,
                    $"Placement system {action}d {ToPrettyString(entity):subject} at {coordinates}");
        }
        // Mono End
    }

    private void OnTilePlacement(PlacementTileEvent ev)
    {
        _player.TryGetSessionById(ev.PlacerNetUserId, out var actor);
        var actorEntity = actor?.AttachedEntity;

        // Mono Start
        var tile = _tileDefinitionManager[ev.Tile.TypeId].Name;
        foreach (var grid in ev.Grids)
        {
            foreach (var index in grid.Indices)
            {
                if (actorEntity != null)
                    _adminLogger.Add(LogType.Tile, LogImpact.High,
                        $"{ToPrettyString(actorEntity.Value):actor} used placement system to set tile {tile} at {index} on {ToPrettyString(grid.Grid)}");
                else if (actor != null)
                    _adminLogger.Add(LogType.Tile, LogImpact.High,
                        $"{actor} used placement system to set tile {tile} at {index} on {ToPrettyString(grid.Grid)}");
                else
                    _adminLogger.Add(LogType.Tile, LogImpact.High,
                        $"Placement system set tile {tile} at {index} on {ToPrettyString(grid.Grid)}");
            }
        }
        // Mono End
    }
}
