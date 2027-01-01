/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using Content.Server._CE.ZLevels.Core;
using Content.Server._Mono.Planets; // Mono
using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Server.GameObjects;
using Robust.Shared.Console;
using Robust.Shared.Map;

namespace Content.Server._CE.ZLevels.Mapping.Commands;

[AdminCommand(AdminFlags.Server | AdminFlags.Mapping)]
public sealed partial class CECombineZNetworkCommand : LocalizedEntityCommands
{
    [Dependency] private IEntityManager _entities = default!;
    private MapSystem Map => _entities.System<MapSystem>();
    [Dependency] private CEZLevelsSystem _zLevels = default!;
    [Dependency] private MetaDataSystem _meta = default!;

    public override string Command => "znetwork-combine";
    public override string Description => "Connects a number of maps into a common network of z-levels. Does not work if one of the maps is already in the z-level network";

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return CompletionResult.FromHintOptions(CompletionHelper.MapIds(_entities), "Map Id in order from ground to sky");
    }

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length < 2) // Mono
        {
            shell.WriteError("Not enough maps to form a network of levels");
            return;
        }

        // Mono Start
        List<EntityUid> maps = new();
        int? origin = null;
        // Mono End
        foreach (var arg in args)
        {
            if (!int.TryParse(arg, out var mapIdInt))
            {
                shell.WriteError($"Cannot parse `{arg}` into mapId");
                return;
            }

            var mapId = new MapId(mapIdInt);

            if (mapId == MapId.Nullspace)
            {
                shell.WriteError($"Cannot parse NullSpace");
                return;
            }

            if (!Map.TryGetMap(mapId, out var uid)) // Mono
            {
                shell.WriteError($"Map {mapId} dont exist");
                return;
            }

            if (maps.Contains(uid.Value)) // Mono
            {
                shell.WriteError($"Duplication maps: {mapId}");
                return;
            }

            // Mono Start
            if (_zLevels.TryGetMapNetwork(uid.Value, out _))
            {
                shell.WriteError(Loc.GetString("cmd-znetwork-combine-in-use", ("mapId", mapId)));
                return;
            }

            if (_entities.TryGetComponent<PlanetMapComponent>(uid.Value, out var planet) && planet.ZLevelOrigin)
            {
                if (origin != null)
                {
                    shell.WriteError(Loc.GetString("cmd-znetwork-combine-multiple-origins"));
                    return;
                }

                origin = maps.Count;
            }

            maps.Add(uid.Value);
            // Mono End
        }

        var network = _zLevels.CreateMapNetwork();
        _meta.SetEntityName(network, $"Combined zNetwork: {network.Owner.Id}");
        // Mono Start
        var ground = origin ?? 0;
        var dict = new Dictionary<EntityUid, int>(maps.Count);
        for (var i = ground; i >= 0; i--)
            dict.Add(maps[i], i - ground);
        for (var i = ground + 1; i < maps.Count; i++)
            dict.Add(maps[i], i - ground);
        // Mono End

        var success = _zLevels.TryAddMapsIntoNetwork(network, dict);

        if (success)
            shell.WriteLine($"Created z-level network! Z-Network entity: {network}");
        else
            shell.WriteLine($"Created z-level network {network}, but something went wrong!");
    }
}
