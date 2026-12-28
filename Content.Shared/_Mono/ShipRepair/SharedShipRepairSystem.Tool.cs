using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Shared._Mono.Engineering;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Charges.Components;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Content.Shared._Mono.Ships.Components.Hullmods;

namespace Content.Shared._Mono.ShipRepair;

public abstract partial class SharedShipRepairSystem
{
    private void InitTool()
    {
        SubscribeLocalEvent<ShipRepairToolComponent, AfterInteractEvent>(OnAfterInteract);
        SubscribeLocalEvent<ShipRepairToolComponent, ShipRepairDoAfterEvent>(OnRepairDoAfter);
        SubscribeLocalEvent<ShipRepairToolComponent, SealBreachEvent>(OnSeal);
        SubscribeLocalEvent<ShipRepairToolComponent, ApplyHullSealEvent>(OnSealFinished);
    }

    private void OnAfterInteract(Entity<ShipRepairToolComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || !_transform.IsValid(args.ClickLocation)
            || !_interaction.TryGetUsedEntity(args.User, out var used) || used != ent.Owner
            || !TryResolveGrid(args.ClickLocation, out var grid, out var local))
            return;

        var indices = _map.LocalToTile(grid, grid.Comp, local);
        if (args.Target is { } target &&
            (Transform(target).GridUid is { } targetGrid && targetGrid != grid.Owner ||
             !args.CanReach && !_map.IsAnchored(grid, indices, target)))
            return;

        if (!CanReachRepairTarget(args.User, grid, indices, local.Position))
            return;

        if (!CanRepairGrid(grid, ent))
        {
            _popup.PopupClient(Loc.GetString("ship-repair-tool-fail-whitelist"), ent, args.User, PopupType.MediumCaution);
            return;
        }

        if (!TryComp<ShipRepairDataComponent>(grid, out var data))
        {
            _popup.PopupClient(Loc.GetString("ship-repair-tool-no-data"), ent, args.User, PopupType.MediumCaution);
            return;
        }

        if (!TryGetChunk(data, indices, out var chunk))
            return;

        var plan = new ShipRepairDoAfterEvent
        {
            TargetGrid = GetNetEntity(grid),
            Revision = data.Revision,
            TargetGridIndices = indices,
            LocalClick = local.Position,
            CurrentTile = _map.GetTileRef(grid, indices).Tile.TypeId,
            StoredTile = GetStoredTile(chunk, indices, data.ChunkSize),
        };

        // first try repair tile if we can
        float delay;
        if (NeedsTile(ent.Comp, plan))
        {
            plan.Cost = ent.Comp.TileRepairCost;
            delay = ent.Comp.TileRepairTime;
        }
        else if (!SelectEntities(ent, args.User, grid, data, chunk, plan, out delay))
            return;

        if (plan.Cost < 0 || _charges.HasInsufficientCharges(ent, plan.Cost))
        {
            _popup.PopupClient(Loc.GetString("ship-repair-tool-insufficient-ammo", ("cost", plan.Cost)), ent, args.User);
            return;
        }

        if(TryComp<ShipIncreasedRepairSpeedGridComponent>(grid, out var repairComp)) //faster repairs hullmod
            delay *= repairComp.DelayCoefficient;
        var doAfter = new DoAfterArgs(EntityManager, args.User, delay * ent.Comp.RepairTimeMultiplier, plan, ent, used: ent)
        {
            NeedHand = true,
            BreakOnMove = true,
            BreakOnDamage = true,
            MovementThreshold = 0.5f,
            DuplicateCondition = DuplicateConditions.SameEvent,
            CancelDuplicate = false,
        };

        if (!_doAfter.TryStartDoAfter(doAfter, out var job))
            return;

        if (TryComp<WorkPlanComponent>(args.User, out var order) && order.Dispatch && order.Tool == ent.Owner)
        {
            order.Job = job;
            _audio.PlayPvs(ent.Comp.RepairSound, ent);
        }
        else
            _audio.PlayPredicted(ent.Comp.RepairSound, ent, args.User);
        args.Handled = true;
        // we don't need to spawn it on server, however this makes serverside failures make the effect anyway
        if (_net.IsClient && _timing.IsFirstTimePredicted)
        {
            // needed so it doesn't fall off if in space
            var effect = SpawnAttachedTo(ent.Comp.ConstructEffect, new EntityCoordinates(grid, Vector2.Zero));
            _parent.SetForceParent(effect, _map.GridTileToLocal(grid, grid.Comp, indices));
        }
    }

    private static bool NeedsTile(ShipRepairToolComponent tool, ShipRepairDoAfterEvent plan)
    {
        return tool.EnableTileRepair && plan.StoredTile != Tile.Empty.TypeId && plan.StoredTile != plan.CurrentTile;
    }

    private bool SelectEntities(Entity<ShipRepairToolComponent> tool, EntityUid user, Entity<MapGridComponent> grid,
        ShipRepairDataComponent data, ShipRepairChunk chunk, ShipRepairDoAfterEvent plan, out float delay)
    {
        delay = 0f;
        if (!tool.Comp.EnableEntityRepair || plan.CurrentTile == Tile.Empty.TypeId)
            return false;

        var alreadyExists = false;
        long requested = 0;
        TryComp<LimitedChargesComponent>(tool, out var charges);
        for (var id = 0; id < chunk.NextUid; id++)
        {
            if (!chunk.Entities.TryGetValue(id, out var spec)
                || !TryGetCandidate(tool, grid, data, chunk, plan, spec, ref alreadyExists, out var repairable, out _))
                continue;

            var cost = repairable.RepairCost;
            requested += cost;
            if (cost > int.MaxValue - plan.Cost || charges != null && _charges.HasInsufficientCharges(tool, plan.Cost + cost, charges))
                continue;

            plan.Cost += cost;
            delay += repairable.RepairTime;
            plan.Targets ??= new();
            plan.Targets.Add(new ShipRepairTarget(id, spec.ProtoIndex, spec.OriginalEntity, cost));
        }

        if (requested > plan.Cost)
            _popup.PopupClient(Loc.GetString("ship-repair-tool-insufficient-ammo", ("cost", requested)), tool, user);
        else if (plan.Targets == null && alreadyExists && _net.IsServer && tool.Comp.CheckPreExistingEntities)
            _popup.PopupEntity(Loc.GetString("ship-repair-tool-entity-exists"), tool, user, PopupType.SmallCaution);

        if (plan.Targets == null)
            return false;

        delay /= MathF.Pow(plan.Targets.Count, tool.Comp.MultiRepairPower);
        return true;
    }

    private bool TryGetCandidate(Entity<ShipRepairToolComponent> tool, Entity<MapGridComponent> grid,
        ShipRepairDataComponent data, ShipRepairChunk chunk, ShipRepairDoAfterEvent plan, ShipRepairEntitySpecifier spec,
        ref bool alreadyExists, [NotNullWhen(true)] out ShipRepairableComponent? repairable, out EntityUid? remove)
    {
        repairable = null;
        remove = null;
        var radius = tool.Comp.EntitySearchRadius;
        if (Vector2.DistanceSquared(spec.LocalPosition, plan.LocalClick) > radius * radius
            || _map.LocalToTile(grid, grid.Comp, new EntityCoordinates(grid, spec.LocalPosition)) != plan.TargetGridIndices
            || !TryGetPrototype(data, spec, out var proto)
            || !proto.TryComp(out repairable, Factory) || repairable.RepairCost < 0
            || !CanRepairPrototype(tool, proto))
            return false;

        if (CanReinstate(spec, out remove) && !HasConflict(grid, plan.TargetGridIndices, chunk, spec, proto))
            return true;

        alreadyExists = true;
        return false;
    }

    private void OnRepairDoAfter(Entity<ShipRepairToolComponent> ent, ref ShipRepairDoAfterEvent args)
    {
        if (_net.IsClient || args.Cancelled || args.Handled || args.Used != ent.Owner
            || !IsLive(args.User) || !IsLive(ent) || !_interaction.TryGetUsedEntity(args.User, out var used) || used != ent.Owner
            || !TryGetEntity(args.TargetGrid, out var uid) || !IsLive(uid.Value)
            || !TryComp<MapGridComponent>(uid, out var component) || !TryComp<ShipRepairDataComponent>(uid, out var data)
            || data.Revision != args.Revision || !CanRepairGrid(uid.Value, ent))
            return;

        Entity<MapGridComponent> grid = (uid.Value, component);
        var indices = args.TargetGridIndices;
        if (!TryGetChunk(data, indices, out var chunk) || GetStoredTile(chunk, indices, data.ChunkSize) != args.StoredTile
            || _map.GetTileRef(grid, indices).Tile.TypeId != args.CurrentTile
            || !CanReachRepairTarget(args.User, grid, indices, args.LocalClick))
            return;

        if (args.Cost < 0 || _charges.HasInsufficientCharges(ent, args.Cost))
        {
            _popup.PopupEntity(Loc.GetString("ship-repair-tool-insufficient-ammo", ("cost", args.Cost)), ent, args.User);
            return;
        }

        if (args.Targets == null)
        {
            if (!NeedsTile(ent.Comp, args) || args.Cost != ent.Comp.TileRepairCost
                || !TryRepairTile(grid, indices, args.StoredTile))
                return;

            _charges.UseCharges(ent, args.Cost);
        }
        else if (!TryRepairEntities(ent, grid, data, chunk, args))
        {
            if (IsLive(args.User))
                _popup.PopupEntity(Loc.GetString("ship-repair-tool-failed"), args.User, args.User, PopupType.SmallCaution);
            return;
        }

        args.Handled = true;
    }

    private bool TryRepairEntities(Entity<ShipRepairToolComponent> tool, Entity<MapGridComponent> grid,
        ShipRepairDataComponent data, ShipRepairChunk chunk, ShipRepairDoAfterEvent plan)
    {
        if (!tool.Comp.EnableEntityRepair || plan.CurrentTile == Tile.Empty.TypeId || NeedsTile(tool.Comp, plan)
            || plan.Targets is not { Count: > 0 } targets)
            return false;

        var batch = new (EntityUid? Remove, EntityUid Spawned)[targets.Count];
        var previous = -1;
        var cost = 0;
        var alreadyExists = false;
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (target.Id <= previous || !chunk.Entities.TryGetValue(target.Id, out var spec)
                || spec.ProtoIndex != target.ProtoIndex || spec.OriginalEntity != target.Original
                || !TryGetCandidate(tool, grid, data, chunk, plan, spec, ref alreadyExists, out var repairable, out batch[i].Remove)
                || repairable.RepairCost != target.Cost || target.Cost > int.MaxValue - cost)
                return false;

            cost += target.Cost;
            previous = target.Id;
        }

        if (cost != plan.Cost)
            return false;

        var committed = false;
        try
        {
            for (var i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                var spec = chunk.Entities[target.Id];
                if (!TrySpawnRepair(grid, spec, data.EntityPalette[target.ProtoIndex], out batch[i].Spawned))
                    return false;
            }

            if (!IsLive(grid) || !IsLive(tool) || data.Deleted || data.Revision != plan.Revision
                || _charges.HasInsufficientCharges(tool, cost))
                return false;

            for (var i = 0; i < targets.Count; i++)
            {
                var spec = chunk.Entities[targets[i].Id];
                if (spec.OriginalEntity != targets[i].Original || !IsInstalled(grid, spec, batch[i].Spawned) ||
                    !HasRequiredMount(batch[i].Spawned))
                    return false;
            }

            var key = GetRepairChunkIndices(plan.TargetGridIndices, data.ChunkSize);
            _charges.UseCharges(tool, cost);
            for (var i = 0; i < targets.Count; i++)
                RecordRepair(data, key, targets[i].Id, GetNetEntity(batch[i].Spawned));
            Dirty(grid, data);
            committed = true;
            foreach (var entity in _map.GetAnchoredEntities(grid, plan.TargetGridIndices))
            {
                if (!TryComp<TemporaryHullSealComponent>(entity, out var seal) || seal.Revision != plan.Revision)
                    continue;
                foreach (var target in targets)
                {
                    if (target.ProtoIndex == seal.OriginalIndex)
                        QueueDel(entity);
                }
            }
        }
        finally
        {
            if (!committed)
            {
                foreach (var entry in batch)
                {
                    if (entry.Spawned.IsValid() && IsLive(entry.Spawned))
                        QueueDel(entry.Spawned);
                }
            }
        }

        foreach (var entry in batch)
        {
            if (entry.Remove is { } original)
                QueueDel(original);
        }

        return true;
    }
}
