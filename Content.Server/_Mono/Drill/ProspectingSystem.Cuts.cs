using Content.Server.Gatherable;
using Content.Server.Gatherable.Components;
using Content.Shared._Mono.Drill;
using Content.Shared.Damage;
using Content.Shared.Destructible;
using Content.Shared.Mining.Components;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.Drill;

public sealed partial class ProspectingSystem
{
    private sealed class SettleCutsEvent : EntityEventArgs;

    [Dependency] private GatherableSystem _gather = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;

    private List<ProspectPocket> _cuts = new();
    private List<Entity<MineableAsteroidComponent>> _mined = new();

    private void InitializeCuts()
    {
        SubscribeLocalEvent<SettleCutsEvent>(OnSettleCuts);
        SubscribeLocalEvent<GatherableComponent, GatheredEvent>(OnGathered);
        SubscribeLocalEvent<ProspectRockComponent, RockChippedEvent>(OnChipped);
        SubscribeLocalEvent<MineableAsteroidComponent, GridSplitEvent>(OnAsteroidSplit);
        SubscribeLocalEvent<ProspectRockComponent, DamageChangedEvent>(OnDamaged);
        SubscribeLocalEvent<ProspectRockComponent, DestructionEventArgs>(OnDestroyed);
        SubscribeLocalEvent<ProspectRockComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<ProspectRockComponent, MoveEvent>(OnMoved);
        SubscribeLocalEvent<ProspectRockComponent, AnchorStateChangedEvent>(OnAnchorChanged);
        SubscribeLocalEvent<ProspectableAsteroidComponent, GridSplitEvent>(OnSplit);
    }

    private void OnChipped(Entity<ProspectRockComponent> rock, ref RockChippedEvent args)
    {
        var pocket = rock.Comp.Pocket;
        if (pocket.Chip(rock.Owner, args.Ship) && args.Stage != 0)
            Progress(pocket);
    }

    private void Progress(ProspectPocket pocket)
    {
        var progress = CutProgress(pocket);
        var query = EntityQueryEnumerator<ActiveSurveyComponent>();
        while (query.MoveNext(out var actor, out var survey))
        {
            if (!survey.Marks.Contains(pocket) || !CanSurvey(actor, survey, out var console) ||
                !Visible(pocket.Grid, survey.Console) || !InRange(pocket, LocalOrigin(survey, pocket.Grid), console.Range))
                continue;

            _ui.ServerSendUiMessage(survey.Console, survey.Key, new SeamFracture
            {
                Asteroid = GetNetEntity(pocket.Grid),
                Entry = pocket.Steps[0].Position,
                Progress = progress,
            }, actor);
        }
        UpdateLaserMarks(pocket, progress);
    }

    private void OnGathered(EntityUid uid, GatherableComponent rock, GatheredEvent args)
    {
        if (rock.ShipMiningHardness <= 0)
            return;

        var ship = HasComp<ShipMiningToolComponent>(args.Gatherer);
        var xform = Transform(uid);
        if (ship && xform.Anchored && TryComp<MineableAsteroidComponent>(xform.ParentUid, out var asteroid) &&
            TryComp<MapGridComponent>(xform.ParentUid, out var grid))
        {
            if (_mined.Count == 0 && _cuts.Count == 0)
                QueueLocalEvent(new SettleCutsEvent());
            var cleared = asteroid.Cleared ??= new();
            if (cleared.Count == 0)
                _mined.Add((xform.ParentUid, asteroid));
            cleared.Add((_maps.CoordinatesToTile(xform.ParentUid, grid, xform.Coordinates), Tile.Empty));
        }

        if (!TryComp<ProspectRockComponent>(uid, out var mark) || mark.Pocket.Spent)
            return;

        var pocket = mark.Pocket;
        if (args.Gatherer is not { } cutter || !xform.Anchored || xform.ParentUid != pocket.Grid ||
            !ship && !HasComp<LaserProspectorComponent>(cutter))
        {
            pocket.Collapse();
            return;
        }

        if (uid != pocket.Support.Uid && (!ship || FindSurvey(cutter, pocket) == null))
        {
            pocket.Collapse();
            return;
        }
        if (pocket.Gather(uid, cutter, ship))
        {
            if (_mined.Count == 0 && _cuts.Count == 0)
                QueueLocalEvent(new SettleCutsEvent());
            _cuts.Add(pocket);
        }
        else if (!pocket.Spent && pocket.PendingCutter == null)
            Progress(pocket);
    }

    private void OnAsteroidSplit(Entity<MineableAsteroidComponent> asteroid, ref GridSplitEvent args)
    {
        const IFFFlags rockFlags = IFFFlags.HideLabel | IFFFlags.HideLabelAlways | IFFFlags.AlwaysShowColor;
        TryComp<IFFComponent>(asteroid.Owner, out var iff);
        foreach (var grid in args.NewGrids)
        {
            EnsureComp<MineableAsteroidComponent>(grid).Floor = asteroid.Comp.Floor;
            if (iff == null || (iff.Flags & (rockFlags | IFFFlags.IsPlayerShuttle)) != rockFlags)
                continue;

            _shuttles.AddIFFFlag(grid, rockFlags);
            _shuttles.SetIFFColor(grid, iff.Color);
        }
    }

    private bool CanClear(Entity<MapGridComponent> grid, Vector2i index, MineableAsteroidComponent asteroid)
    {
        if (!_maps.TryGetTileRef(grid.Owner, grid.Comp, index, out var tile) || _tiles[tile.Tile.TypeId].ID != asteroid.Floor)
            return false;

        foreach (var uid in _maps.GetAnchoredEntities(grid, index))
        {
            if (!EntityManager.IsQueuedForDeletion(uid))
                return false;
        }
        return true;
    }

    private void ClearMinedTiles()
    {
        foreach (var (uid, asteroid) in _mined)
        {
            var cleared = asteroid.Cleared!;
            if (TryComp<MapGridComponent>(uid, out var grid) && !EntityManager.IsQueuedForDeletion(uid))
            {
                for (var i = cleared.Count - 1; i >= 0; i--)
                {
                    if (!CanClear((uid, grid), cleared[i].GridIndices, asteroid))
                        cleared.RemoveAt(i);
                }
                if (cleared.Count != 0)
                    _maps.SetTiles(uid, grid, cleared);
            }
            cleared.Clear();
        }
        _mined.Clear();
    }

    private static void LostRock(EntityUid uid, ProspectRockComponent rock)
    {
        if (rock.Pocket is { Spent: false } pocket && !pocket.Cleared(uid))
            pocket.Collapse();
    }

    private void OnDamaged(EntityUid uid, ProspectRockComponent rock, DamageChangedEvent args)
    {
        if (args.DamageIncreased && uid != rock.Pocket.Support.Uid)
            LostRock(uid, rock);
    }

    private void OnDestroyed(EntityUid uid, ProspectRockComponent rock, DestructionEventArgs args)
    {
        if (CompOrNull<GatherableComponent>(uid)?.Gathered != true)
            LostRock(uid, rock);
    }

    private void OnShutdown(EntityUid uid, ProspectRockComponent rock, ComponentShutdown args) => LostRock(uid, rock);
    private void OnMoved(Entity<ProspectRockComponent> rock, ref MoveEvent args) => LostRock(rock.Owner, rock.Comp);
    private void OnAnchorChanged(Entity<ProspectRockComponent> rock, ref AnchorStateChangedEvent args) => LostRock(rock.Owner, rock.Comp);

    private void OnSplit(Entity<ProspectableAsteroidComponent> asteroid, ref GridSplitEvent args)
    {
        ProspectableAsteroidComponent? source = asteroid.Comp;
        foreach (var grid in args.NewGrids)
        {
            if (TryCopyComponent(asteroid.Owner, grid, ref source, out var fragment))
                fragment.Pockets = asteroid.Comp.Pockets == null ? null : [];
        }

        if (asteroid.Comp.Pockets == null)
            return;

        foreach (var pocket in asteroid.Comp.Pockets)
        {
            if (pocket.Spent)
                continue;

            for (var i = pocket.Flanks.Count - 1; i >= 0; i--)
            {
                var flank = pocket.Flanks[i].Uid;
                if (TryComp<TransformComponent>(flank, out var xform) && xform.Anchored &&
                    Array.IndexOf(args.NewGrids, xform.ParentUid) >= 0 && !EntityManager.IsQueuedForDeletion(flank))
                    pocket.Flanks.RemoveAt(i);
            }
            if (!IntactVeins(pocket))
            {
                pocket.Invalidate();
                continue;
            }
            for (var i = pocket.Index; i < pocket.Steps.Length; i++)
            {
                if (pocket.NextCleared && i == pocket.Index + 1)
                    continue;
                if (!Intact(pocket.Steps[i], asteroid.Owner))
                {
                    pocket.Invalidate();
                    break;
                }
            }
        }
    }

    private bool Intact(ProspectRock rock, EntityUid grid)
    {
        return TryComp(rock.Uid, out TransformComponent? transform) && transform.Anchored &&
               transform.ParentUid == grid && transform.LocalPosition == rock.Position &&
               TryComp<GatherableComponent>(rock.Uid, out var gatherable) && !gatherable.Gathered &&
               !TerminatingOrDeleted(rock.Uid) && !EntityManager.IsQueuedForDeletion(rock.Uid);
    }

    private bool IntactVeins(ProspectPocket pocket)
    {
        if (!TryComp<ProspectableAsteroidComponent>(pocket.Grid, out var asteroid))
            return false;

        var missing = 0;
        foreach (var flank in pocket.Flanks)
        {
            if (!Intact(flank, pocket.Grid) && ++missing > asteroid.LooseRocks)
            {
                pocket.Collapse();
                return false;
            }
        }
        foreach (var rock in pocket.Veins)
        {
            if (!Intact(rock, pocket.Grid) || !TryComp<OreVeinComponent>(rock.Uid, out var vein) ||
                vein.PreventSpawning || vein.CurrentOre != pocket.Ore)
                return false;
        }
        return true;
    }

    internal void BeginCut(ProspectRockComponent mark, EntityUid cutter, bool ship, int hardness)
    {
        var pocket = mark.Pocket;
        if (!TryComp<ProspectableAsteroidComponent>(pocket.Grid, out var asteroid) ||
            (ship ? FindSurvey(cutter, pocket) == null : !LaserCanCut(cutter, pocket)))
        {
            pocket.Collapse();
            return;
        }
        mark.RequiredWork = hardness * Math.Max(1, asteroid.WorkMultiplier);
    }

    internal bool StopPiercing(EntityUid rock, EntityUid? weapon)
    {
        return weapon is { } gun && TryComp<ProspectRockComponent>(rock, out var mark) &&
               mark.Pocket.StopsPiercing(rock) && HasComp<ShipMiningToolComponent>(gun) &&
               FindSurvey(gun, mark.Pocket) != null;
    }

    private ActiveSurveyComponent? FindSurvey(EntityUid cutter, ProspectPocket pocket)
    {
        if (!TryComp<TransformComponent>(cutter, out var transform) || !transform.Anchored ||
            TerminatingOrDeleted(cutter) || EntityManager.IsQueuedForDeletion(cutter))
            return null;

        var weapon = !HasComp<ShipDrillComponent>(cutter);
        var query = EntityQueryEnumerator<ActiveSurveyComponent>();
        while (query.MoveNext(out var actor, out var survey))
        {
            if (survey.CanCut(transform.ParentUid, cutter, weapon) && survey.Marks.Contains(pocket) &&
                CanSurvey(actor, survey, out var console) && Visible(pocket.Grid, survey.Console) &&
                InRange(pocket, LocalOrigin(survey, pocket.Grid), console.Range))
                return survey;
        }
        return null;
    }

    private void OnSettleCuts(SettleCutsEvent args)
    {
        foreach (var pocket in _cuts)
        {
            if (pocket.PendingCutter is not { } cutter)
                continue;

            var survey = HasComp<ShipMiningToolComponent>(cutter) ? FindSurvey(cutter, pocket) : null;
            if ((survey == null && !LaserCanCut(cutter, pocket)) || !IntactVeins(pocket) ||
                !TryComp<ProspectableAsteroidComponent>(pocket.Grid, out var asteroid) ||
                !asteroid.Ores.TryGetValue(pocket.Ore, out var ore))
            {
                pocket.Collapse();
                continue;
            }
            if (!pocket.TrySettle(out _))
                continue;
            if (!pocket.Spent)
            {
                Progress(pocket);
                continue;
            }

            for (var i = 0; i < pocket.Veins.Length; i++)
                _gather.Gather(pocket.Veins[i].Uid, cutter, spawnOnGatherer: cutter == survey?.Drill, bonusOre: pocket.BonusForVein(i));

            if (survey != null)
                survey.Freed = ore;
            else
                LaserFreed(cutter, ore);
        }

        ClearMinedTiles();
        if (_cuts.Count == 0)
            return;

        _cuts.Clear();
        RefreshSurveys();
    }
}
