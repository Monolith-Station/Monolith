using Content.Server.Administration;
using Content.Server.Administration.Logs;
using Content.Shared.Administration;
using Content.Shared.Database;
using Content.Shared._Mono.ShipRepair.Components;
using Robust.Shared.Console;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.ShipRepair;

public sealed partial class ShipRepairSystem
{
    [Dependency] private IConsoleHost _conHost = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;

    private void InitCommands()
    {
        _conHost.RegisterCommand("repairgrid", RepairGridCmd);
        _conHost.RegisterCommand("snapshotgrid", SnapshotGridCmd);
    }

    private bool TryGetGrid(IConsoleShell shell, string command, string[] args, out Entity<MapGridComponent> grid)
    {
        grid = default;
        if (args.Length != 1 || !EntityManager.TryParseNetEntity(args[0], out var uid)
            || !IsLive(uid.Value) || !TryComp<MapGridComponent>(uid, out var component))
        {
            _adminLog.Add(LogType.Action, $"{(object?) shell.Player ?? "server console":actor} {command} rejected: invalid grid");
            shell.WriteError(Loc.GetString("ship-repair-command-invalid-grid"));
            return false;
        }

        grid = (uid.Value, component);
        return true;
    }

    [AdminCommand(AdminFlags.Admin)]
    public void RepairGridCmd(IConsoleShell shell, string argstr, string[] args)
    {
        if (!TryGetGrid(shell, "repairgrid", args, out var grid))
            return;

        if (!TryComp<ShipRepairDataComponent>(grid, out var data))
        {
            _adminLog.Add(LogType.Action, $"{(object?) shell.Player ?? "server console":actor} repairgrid on {ToPrettyString(grid)}: no snapshot");
            shell.WriteError(Loc.GetString("ship-repair-tool-no-data"));
            return;
        }

        var tileSet = new List<(Vector2i, Tile)>();
        foreach (var (chunkPos, chunk) in data.Chunks)
        {
            for (var i = 0; i < chunk.Tiles.Length; i++)
            {
                var stored = chunk.Tiles[i];
                if (stored == Tile.Empty.TypeId)
                    continue;

                var indices = chunkPos * data.ChunkSize + new Vector2i(i % data.ChunkSize, i / data.ChunkSize);
                if (_map.GetTileRef(grid, indices).Tile.TypeId != stored && CanPlaceTile(grid, indices))
                    tileSet.Add((indices, new Tile(stored)));
            }
        }

        if (tileSet.Count > 0)
            _map.SetTiles(grid, grid.Comp, tileSet);

        var repaired = 0;
        var removed = 0;
        foreach (var (chunkPos, chunk) in data.Chunks)
        {
            foreach (var (id, spec) in chunk.Entities)
            {
                if (IsInstalled(grid, spec) || !TryGetPrototype(data, spec, out var proto))
                    continue;

                var coords = new EntityCoordinates(grid, spec.LocalPosition);
                var indices = _map.LocalToTile(grid, grid.Comp, coords);
                if (_map.GetTileRef(grid, indices).Tile.IsEmpty || HasConflict(grid, indices, chunk, spec, proto))
                    continue;

                var original = GetEntity(spec.OriginalEntity);
                if (original is { } uid && IsLive(uid) && Transform(uid).MapID != Transform(grid).MapID)
                    continue;

                if (!TrySpawnRepair(grid, spec, proto, out var spawned))
                    continue;

                RecordRepair(data, chunkPos, id, GetNetEntity(spawned));
                repaired++;
                if (original is { } old && IsLive(old))
                {
                    QueueDel(old);
                    removed++;
                }
            }
        }

        if (repaired != 0)
            Dirty(grid, data);

        _adminLog.Add(LogType.Action, LogImpact.High,
            $"{(object?) shell.Player ?? "server console":actor} repairgrid on {ToPrettyString(grid)}: {tileSet.Count} tiles, {repaired} entities restored, {removed} originals queued for deletion");
    }

    [AdminCommand(AdminFlags.Admin)]
    public void SnapshotGridCmd(IConsoleShell shell, string argstr, string[] args)
    {
        if (!TryGetGrid(shell, "snapshotgrid", args, out var grid))
            return;

        var replaced = HasComp<ShipRepairDataComponent>(grid);
        GenerateRepairData(grid);
        var data = Comp<ShipRepairDataComponent>(grid);
        _adminLog.Add(LogType.Action, LogImpact.High,
            $"{(object?) shell.Player ?? "server console":actor} snapshotgrid on {ToPrettyString(grid)}: {(replaced ? "replaced" : "created")} revision {data.Revision}, {data.Chunks.Count} chunks");
    }
}
