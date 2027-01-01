using Content.Server.Spreader;
using Content.Shared._ES.TileFires;
using Content.Shared.Maps;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Crocus;

public sealed partial class CrocusFireSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private IGameTiming _timing = default!;

    private TimeSpan _nextUpdate;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ESTileFireComponent, EntityTerminatingEvent>(OnBurnedOut);
    }

    public void ConfigureFire(EntityUid? map, TileRef tile, ESTileFireComponent fire)
    {
        if (!TryComp<CrocusFireComponent>(map, out var rules))
            return;

        fire.SmolderDeleteFireChance = 1f;
        if (CanBurn(rules, tile))
        {
            fire.MinSmolderTime = rules.MinBurnTime;
            fire.MaxSmolderTime = rules.MaxBurnTime;
            return;
        }

        fire.MinSmolderTime = fire.MaxSmolderTime = rules.PatchTime;
        fire.BaseSpreadChance = 0f;
    }

    private bool CanBurn(CrocusFireComponent rules, TileRef tile)
    {
        return rules.Grass.Contains(_turf.GetContentTileDefinition(tile).ID) &&
               !rules.Scorched.Contains((tile.GridUid, tile.GridIndices));
    }

    public void FilterSpread(EntityUid uid, ref SpreadNeighborsEvent args, out EntityUid? crocusMap)
    {
        crocusMap = null;
        var neighbors = args.NeighborFreeTiles;
        if (neighbors.Count == 0)
            return;

        var xform = Transform(uid);
        if (!TryComp<CrocusFireComponent>(xform.MapUid, out var rules))
            return;

        crocusMap = xform.MapUid;
        if (xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid) ||
            !CanBurn(rules, _map.GetTileRef((grid, mapGrid), xform.Coordinates)))
        {
            neighbors.Clear();
            return;
        }

        for (var i = neighbors.Count - 1; i >= 0; i--)
        {
            if (!CanBurn(rules, neighbors[i].Tile))
                neighbors.RemoveAt(i);
        }
    }

    private void OnBurnedOut(Entity<ESTileFireComponent> ent, ref EntityTerminatingEvent args)
    {
        var xform = Transform(ent);
        if (!TryComp<CrocusFireComponent>(xform.MapUid, out var rules) ||
            xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid) ||
            TerminatingOrDeleted(grid))
            return;

        var tile = _map.GetTileRef((grid, mapGrid), xform.Coordinates);
        if (!CanBurn(rules, tile))
            return;

        rules.Scorched.Add((grid, tile.GridIndices));
        rules.Recovery.Enqueue((grid, tile.GridIndices, _timing.CurTime + rules.ScorchTime));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        if (now < _nextUpdate)
            return;

        _nextUpdate = now + TimeSpan.FromSeconds(1);
        var maps = EntityQueryEnumerator<CrocusFireComponent>();
        while (maps.MoveNext(out _, out var rules))
        {
            while (rules.Recovery.TryPeek(out var entry) && entry.Until <= now)
            {
                rules.Recovery.Dequeue();
                rules.Scorched.Remove((entry.Grid, entry.Tile));
            }
        }
    }
}
