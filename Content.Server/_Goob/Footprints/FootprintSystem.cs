// SPDX-FileCopyrightText: 2025 August Eymann <august.eymann@gmail.com>
// SPDX-FileCopyrightText: 2025 BombasterDS <deniskaporoshok@gmail.com>
// SPDX-FileCopyrightText: 2025 BombasterDS2 <shvalovdenis.workmail@gmail.com>
// SPDX-FileCopyrightText: 2025 GoobBot <uristmchands@proton.me>
// SPDX-FileCopyrightText: 2025 Hagvan <22118902+Hagvan@users.noreply.github.com>
// SPDX-FileCopyrightText: 2025 Ilya246 <57039557+Ilya246@users.noreply.github.com>
// SPDX-FileCopyrightText: 2025 Ilya246 <ilyukarno@gmail.com>
// SPDX-FileCopyrightText: 2025 Solstice <solsticeofthewinter@gmail.com>
// SPDX-FileCopyrightText: 2025 SolsticeOfTheWinter <solsticeofthewinter@gmail.com>
// SPDX-FileCopyrightText: 2025 gus <august.eymann@gmail.com>
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Server.Carrying;
using Content.Server.Fluids.EntitySystems;
using Content.Server.Spreader;
using Content.Shared._Goob.Footprints;
using Content.Shared.Buckle;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Fluids.Components;
using Content.Shared.Gravity;
using Content.Shared.Maps;
using Content.Shared.Standing;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Goob.Footprints;

// Mono Start - Goobstation #2389, Corvax Next #205 and #266 by ProtoFN (FireNameFN)
[RegisterComponent]
public sealed partial class PendingFootprintMergeComponent : Component
{
    public EntityUid Footprint;
}

public sealed partial class FootprintSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedSolutionContainerSystem _solution = default!;
    [Dependency] private PuddleSystem _puddle = default!;
    [Dependency] private SharedGravitySystem _gravity = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private IPrototypeManager _prototype = default!;

    private EntityQuery<NoFootprintsComponent> _noFootprintsQuery;
    private EntityQuery<PuddleComponent> _puddleQuery;
    private EntityQuery<FootprintComponent> _footprintQuery;
    private Dictionary<EntityUid, bool> _pending = new();
    private Dictionary<EntityUid, bool> _processing = new();
    private (Solution? Target, Solution? Overflow) _puddleMix;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<FootprintOwnerComponent, MoveEvent>(OnMove, after: new[] { typeof(PuddleSystem) });
        SubscribeLocalEvent<PuddleComponent, ComponentStartup>(OnPuddleStartup);
        SubscribeLocalEvent<FootprintComponent, AnchorStateChangedEvent>(OnAnchorChanged);
        SubscribeLocalEvent<FootprintComponent, SolutionContainerChangedEvent>(OnFootprintChanged);
        SubscribeLocalEvent<FootprintComponent, SolutionContainerOverflowEvent>(OnFootprintOverflow);
        SubscribeLocalEvent<PuddleComponent, SolutionContainerOverflowEvent>(OnPuddleOverflow);
        SubscribeLocalEvent<PendingFootprintMergeComponent, SolutionContainerChangedEvent>(OnSpaceAvailable);

        _noFootprintsQuery = GetEntityQuery<NoFootprintsComponent>();
        _puddleQuery = GetEntityQuery<PuddleComponent>();
        _footprintQuery = GetEntityQuery<FootprintComponent>();
    }

    private void OnMove(Entity<FootprintOwnerComponent> entity, ref MoveEvent args)
    {
        var owner = entity.Comp;
        if (args.ParentChanged || args.Component.GridUid is not { } grid || args.NewPosition.EntityId != grid)
        {
            owner.Distance = 0;
            return;
        }

        var delta = args.NewPosition.Position - args.OldPosition.Position;
        var distance = delta.Length();
        if (distance == 0)
            return;

        if (!float.IsFinite(distance) || distance > owner.MaxMoveDistance || _noFootprintsQuery.HasComp(entity.Owner))
        {
            owner.Distance = 0;
            return;
        }

        owner.Distance += distance;
        if (owner.Distance < MathF.Min(owner.FootDistance, owner.BodyDistance))
            return;

        var standing = !_standing.IsDown(entity.Owner);
        var interval = standing ? owner.FootDistance : owner.BodyDistance;
        if (interval <= 0 || owner.Distance < interval)
            return;

        owner.Distance %= interval;
        if (owner.Carried == null && Count<PuddleComponent>() == 0)
            return;

        if (!TryComp<MapGridComponent>(grid, out var mapGrid))
            return;

        var coordinates = args.NewPosition;
        var rotation = standing ? args.NewRotation : delta.ToAngle();
        if (standing)
        {
            coordinates = coordinates.Offset(rotation.RotateVec(new Vector2(owner.NextFootOffset, 0)));
            owner.NextFootOffset = -owner.NextFootOffset;
        }

        var tile = _map.LocalToTile(grid, mapGrid, coordinates);
        Entity<FootprintComponent>? host = null;
        Entity<PuddleComponent>? pool = null;
        foreach (var uid in _map.GetAnchoredEntities(grid, mapGrid, tile))
        {
            if (_puddleQuery.TryComp(uid, out var puddle))
            {
                pool = (uid, puddle);
                if (owner.Carried == null || host != null)
                    break;
            }
            else if (owner.Carried != null && _footprintQuery.TryComp(uid, out var footprint))
                host = (uid, footprint);
        }

        if (pool == null && owner.Carried == null)
            return;

        var floor = _map.GetTileRef(grid, mapGrid, tile);
        if (floor.Tile.IsEmpty || _turf.IsSpace(floor) ||
            !TryComp<PhysicsComponent>(entity.Owner, out var body) || body.BodyStatus != BodyStatus.OnGround ||
            body.LinearVelocity == Vector2.Zero || _gravity.IsWeightless(entity.Owner) ||
            _buckle.IsBuckled(entity.Owner) || HasComp<BeingCarriedComponent>(entity.Owner))
            return;

        Solution? overflow = null;
        if (pool is { } existing)
        {
            if (EntityManager.IsQueuedForDeletion(existing.Owner))
                return;

            overflow = TryPuddleInteraction(owner, existing, standing);
            if (overflow == null)
                return;

            if (!TerminatingOrDeleted(existing.Owner) && !EntityManager.IsQueuedForDeletion(existing.Owner))
                EnsureComp<ActiveEdgeSpreaderComponent>(existing.Owner);
            if (host is { } current && (current.Comp.Deleted || EntityManager.IsQueuedForDeletion(current.Owner)))
                host = null;
        }

        var center = _map.GridTileToLocal(grid, mapGrid, tile);
        if (host == null)
        {
            var uid = SpawnAttachedTo(owner.FootprintPrototype, center);
            host = (uid, Comp<FootprintComponent>(uid));
        }

        if (overflow != null)
        {
            _solution.EnsureSolutionEntity(host.Value.Owner, FootprintComponent.SolutionName, out var reserve);
            var solution = reserve!.Value;
            solution.Comp.Solution.AddSolution(overflow, _prototype);
            _solution.UpdateChemicals(solution, false);
            RequestConversion(host.Value.Owner);
            return;
        }

        FootprintInteraction(owner, host.Value, coordinates.Position - center.Position, rotation, standing);
    }

    private static FixedPoint2 GetPrintVolume(FootprintOwnerComponent owner, bool standing)
    {
        if (owner.Carried is not { } carried)
            return FixedPoint2.Zero;

        var capacity = standing ? owner.MaxFootVolume : owner.MaxBodyVolume;
        var minimum = standing ? owner.MinFootprintVolume : owner.MinBodyprintVolume;
        var maximum = standing ? owner.MaxFootprintVolume : owner.MaxBodyprintVolume;
        if (capacity <= 0 || maximum <= 0)
            return FixedPoint2.Zero;

        var fraction = FixedPoint2.Min(1, carried.Volume / capacity);
        return FixedPoint2.Min(carried.Volume, minimum + (maximum - minimum) * fraction);
    }

    private Solution? TryPuddleInteraction(FootprintOwnerComponent owner, Entity<PuddleComponent> puddle, bool standing)
    {
        if (!_solution.ResolveSolution(puddle.Owner, puddle.Comp.SolutionName, ref puddle.Comp.Solution, out var liquid) ||
            liquid.Volume <= 0)
            return null;

        var capacity = standing ? owner.MaxFootVolume : owner.MaxBodyVolume;
        var carried = owner.Carried;
        var deposit = FixedPoint2.Min(GetPrintVolume(owner, standing), FixedPoint2.Max(0, liquid.AvailableVolume));
        var room = capacity - (carried?.Volume ?? FixedPoint2.Zero) + deposit;
        var pickup = SplitSticky(liquid, room, owner.MinimumPuddleSize);
        if (deposit <= 0 && pickup == null)
            return null;

        if (deposit > 0 && carried != null)
            liquid.AddSolution(carried.SplitSolution(deposit), _prototype);
        if (pickup != null)
        {
            if (carried == null)
                carried = pickup;
            else
                carried.AddSolution(pickup, _prototype);
        }

        owner.Carried = carried != null && carried.Volume > 0 ? carried : null;
        if (deposit > 0)
            return MixPuddle(puddle.Comp.Solution.Value);

        _solution.UpdateChemicals(puddle.Comp.Solution.Value, false);
        return null;
    }

    private Solution? MixPuddle(Entity<SolutionComponent> target, Solution? source = null)
    {
        var previous = _puddleMix;
        _puddleMix = (target.Comp.Solution, null);
        try
        {
            if (source == null)
                _solution.UpdateChemicals(target);
            else
                _solution.TryTransferSolution(target, source, source.Volume);
            return _puddleMix.Overflow;
        }
        finally
        {
            _puddleMix = previous;
        }
    }

    private void OnPuddleOverflow(Entity<PuddleComponent> entity, ref SolutionContainerOverflowEvent args)
    {
        if (args.Handled || !ReferenceEquals(args.SolutionHolder, _puddleMix.Target))
            return;

        if (_puddleMix.Overflow == null)
            _puddleMix.Overflow = args.Overflow;
        else
            _puddleMix.Overflow.AddSolution(args.Overflow, _prototype);
        args.Handled = true;
    }

    private Solution? SplitSticky(Solution liquid, FixedPoint2 amount, FixedPoint2 minimum)
    {
        if (amount <= 0 || liquid.Volume < minimum)
            return null;

        // don't transfer reagents that don't stick to skin to our footsteps
        var eligible = liquid.Volume;
        foreach (var (id, quantity) in liquid.Contents)
        {
            if (!_prototype.Index(id.Prototype).SticksToSkin)
                eligible -= quantity;
        }

        // only make footprints if a puddle contains enough of a reagent that can form footprints
        if (eligible < minimum || eligible <= 0)
            return null;
        if (eligible == liquid.Volume)
            return liquid.SplitSolution(amount);

        var sticky = new List<string>();
        foreach (var (id, _) in liquid.Contents)
        {
            if (_prototype.Index(id.Prototype).SticksToSkin)
                sticky.Add(id.Prototype);
        }
        return liquid.SplitSolutionWithOnly(amount, sticky.ToArray());
    }

    private void FootprintInteraction(FootprintOwnerComponent owner, Entity<FootprintComponent> host,
        Vector2 offset, Angle rotation, bool standing)
    {
        if (EntityManager.IsQueuedForDeletion(host.Owner) || owner.Carried is not { } carried ||
            !_solution.TryGetSolution(host.Owner, FootprintComponent.SolutionName, out var target, out var liquid))
            return;

        var volume = FixedPoint2.Min(GetPrintVolume(owner, standing), liquid.AvailableVolume);
        var maximum = standing ? owner.MaxFootprintVolume : owner.MaxBodyprintVolume;
        if (volume <= 0 || maximum <= 0 || host.Comp.MaxLayers <= 0)
            return;

        var color = carried.GetColor(_prototype).WithAlpha(Math.Clamp(volume.Float() / maximum.Float() * host.Comp.Opacity, 0f, 1f));
        if (!_solution.TryTransferSolution(target.Value, carried, volume))
            return;
        if (carried.Volume <= 0)
            owner.Carried = null;

        if (host.Comp.Deleted || EntityManager.IsQueuedForDeletion(host.Owner) || liquid.Volume <= 0)
            return;

        var layers = host.Comp.Footprints;
        if (layers.Count >= host.Comp.MaxLayers)
            layers.RemoveAt(0);
        layers.Add(new Footprint(offset, rotation, color, standing));
        Dirty(host);
    }

    private void OnAnchorChanged(Entity<FootprintComponent> entity, ref AnchorStateChangedEvent args)
    {
        if (!args.Anchored && !args.Reanchoring)
            QueueDel(entity.Owner);
    }

    private void OnFootprintOverflow(Entity<FootprintComponent> entity, ref SolutionContainerOverflowEvent args)
    {
        if (args.Handled || args.SolutionHolder.Name != FootprintComponent.SolutionName)
            return;

        entity.Comp.OriginalCapacity ??= args.SolutionHolder.MaxVolume;
        args.SolutionHolder.AddSolution(args.Overflow, _prototype);
        args.SolutionHolder.MaxVolume = args.SolutionHolder.Volume;
        args.Handled = true;
        RequestConversion(entity.Owner);
    }

    private void OnFootprintChanged(Entity<FootprintComponent> entity, ref SolutionContainerChangedEvent args)
    {
        if (args.SolutionId != FootprintComponent.SolutionName)
            return;

        if (entity.Comp.OriginalCapacity is { } capacity)
        {
            args.Solution.MaxVolume = FixedPoint2.Max(capacity, args.Solution.Volume);
            if (args.Solution.Volume <= capacity)
                entity.Comp.OriginalCapacity = null;
        }

        if (args.Solution.Volume <= 0)
            _pending.TryAdd(entity.Owner, false);
        else if (args.Solution.AvailableVolume <= 0)
            RequestConversion(entity.Owner);
        else
            _puddle.UpdateEvaporation(entity.Owner, args.Solution);
    }

    private void OnPuddleStartup(Entity<PuddleComponent> entity, ref ComponentStartup args)
    {
        if (Count<FootprintComponent>() == 0)
            return;

        var transform = Transform(entity.Owner);
        if (transform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid))
            return;

        foreach (var uid in _map.GetAnchoredEntities(grid, mapGrid, transform.Coordinates))
        {
            if (_footprintQuery.HasComp(uid))
                _pending.TryAdd(uid, false);
        }
    }

    private void OnSpaceAvailable(Entity<PendingFootprintMergeComponent> entity, ref SolutionContainerChangedEvent args)
    {
        if (args.Solution.AvailableVolume <= 0)
            return;

        RequestConversion(entity.Comp.Footprint);
        RemCompDeferred<PendingFootprintMergeComponent>(entity.Owner);
    }

    public void RequestConversion(EntityUid uid)
    {
        _pending[uid] = true;
    }

    public override void Update(float frameTime)
    {
        if (_pending.Count == 0)
            return;

        (_pending, _processing) = (_processing, _pending);
        foreach (var (uid, convert) in _processing)
        {
            if (_footprintQuery.HasComp(uid) && !EntityManager.IsQueuedForDeletion(uid))
                ToPuddle(uid, convert);
        }
        _processing.Clear();
    }

    private void ToPuddle(EntityUid uid, bool convert)
    {
        if (!_solution.TryGetSolution(uid, FootprintComponent.SolutionName, out var source, out var liquid))
            return;
        if (liquid.Volume <= 0)
        {
            QueueDel(uid);
            return;
        }

        var transform = Transform(uid);
        if (!transform.Anchored || transform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid))
            return;

        var tile = _map.GetTileRef(grid, mapGrid, transform.Coordinates);
        if (tile.Tile.IsEmpty || _turf.IsSpace(tile))
            return;

        if (!_puddle.TryGetPuddle(tile, out var destination))
        {
            if (!convert)
                return;
            destination = SpawnAttachedTo("Puddle", transform.Coordinates);
        }

        if (EntityManager.IsQueuedForDeletion(destination))
        {
            if (convert)
                RequestConversion(uid);
            return;
        }

        if (!_puddleQuery.TryComp(destination, out var puddle) ||
            !_solution.ResolveSolution(destination, puddle.SolutionName, ref puddle.Solution, out var target))
            return;

        if (target.AvailableVolume > 0)
        {
            if (MixPuddle(puddle.Solution.Value, liquid) is { } overflow)
                liquid.AddSolution(overflow, _prototype);
            if (!TerminatingOrDeleted(destination) && !EntityManager.IsQueuedForDeletion(destination))
                EnsureComp<ActiveEdgeSpreaderComponent>(destination);
            if (source.Value.Comp.Deleted || TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid))
                return;
            if (liquid.Volume <= 0)
            {
                QueueDel(uid);
                return;
            }
            _solution.UpdateChemicals(source.Value, false);
        }

        if (TerminatingOrDeleted(destination) || EntityManager.IsQueuedForDeletion(destination))
        {
            if (convert)
                RequestConversion(uid);
            return;
        }

        if (target.AvailableVolume > 0)
            RequestConversion(uid);
        else
            EnsureComp<PendingFootprintMergeComponent>(destination).Footprint = uid;
    }
}
// Mono End
