using System.Numerics;
using System.Threading.Tasks;
using Content.Server._EinsteinEngines.Language;
using Content.Server._NF.CryoSleep;
using Content.Server.Chat.Systems;
using Content.Server.Interaction;
using Content.Server.Radio;
using Content.Server.Salvage.Expeditions;
using Content.Server.Speech;
using Content.Shared.Chat;
using Content.Shared.Clothing;
using Content.Shared.Examine;
using Content.Shared.Interaction.Events;
using Content.Shared.Inventory;
using Content.Shared.Localizations;
using Content.Shared.Maps;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC.Systems;
using Content.Shared.Physics;
using Content.Shared.Radio;
using Content.Shared.Radio.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionSquadSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private InteractionSystem _interaction = default!;
    [Dependency] private ChatSystem _chat = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private MobStateSystem _mobs = default!;

    private List<(ExpeditionSoldierComponent Soldier, bool Whisper)> _listeners = new();
    private EntityUid _speaking;
    private bool _spoken;

    public override void Initialize()
    {
        base.Initialize();
        PrepareCombat();
        InitializeStairs();
        SubscribeLocalEvent<ExpeditionSoldierComponent, MapInitEvent>(OnSoldierInit, after: [typeof(LoadoutSystem)]);
        SubscribeLocalEvent<ExpeditionSoldierComponent, EntitySpokeEvent>(OnSpoke);
        SubscribeLocalEvent<ExpeditionSoldierComponent, Content.Shared.Damage.DamageChangedEvent>(OnImpact);
        SubscribeLocalEvent<GunComponent, DroppedEvent>(OnGunLost);
        SubscribeLocalEvent<ExpeditionSoldierComponent, MobStateChangedEvent>(OnSoldierRevived);
        SubscribeLocalEvent<ExpeditionScavengerComponent, ExaminedEvent>(OnExamineScavenger);
        SubscribeLocalEvent<GunComponent, Robust.Shared.Containers.EntRemovedFromContainerMessage>(OnMagazineRemoved);
        SubscribeLocalEvent<ExpeditionSquadSpawnerComponent, MapInitEvent>(OnSpawnSquad, after: [typeof(LoadoutSystem)]);
    }

    private void OnGunLost(EntityUid gun, GunComponent component, DroppedEvent args)
    {
        var uid = args.User;
        if (!TryComp<ExpeditionSoldierComponent>(uid, out var soldier) || HasComp<ActorComponent>(uid) ||
            gun == soldier.SidearmItem && ExpeditionArmedPrecondition.IsSlung(EntityManager, uid, soldier))
            return;

        soldier.DroppedGun = gun;
        soldier.DropPosition = Transform(uid).Coordinates;
        BeginGunRecovery(soldier);
    }

    private void OnSoldierRevived(EntityUid uid, ExpeditionSoldierComponent soldier, MobStateChangedEvent args)
    {
        if (args.NewMobState != MobState.Alive || args.OldMobState is not (MobState.Critical or MobState.Dead) ||
            !soldier.DroppedGun.IsValid() || HasComp<ActorComponent>(uid))
            return;

        if (!TryComp(soldier.DroppedGun, out TransformComponent? gun) || gun.Anchored ||
            gun.ParentUid != Transform(uid).GridUid || ExpeditionArmedPrecondition.IsSlung(EntityManager, uid, soldier))
        {
            soldier.DroppedGun = default;
            return;
        }

        BeginGunRecovery(soldier);
    }

    private void BeginGunRecovery(ExpeditionSoldierComponent soldier)
    {
        soldier.DroppedAt = _timing.CurTime;
        soldier.NextPickup = soldier.DroppedAt + soldier.ReadyAimTime;
    }

    private void OnSoldierInit(Entity<ExpeditionSoldierComponent> ent, ref MapInitEvent args)
    {
        var soldier = ent.Comp;
        var spread = Math.Clamp(soldier.Variation, 0f, 1f);
        soldier.AimTime *= _random.NextFloat(1 - spread, 1 + spread);
        soldier.ReadyAimTime *= _random.NextFloat(1 - spread, 1 + spread);
        soldier.CombatInterval *= _random.NextFloat(1 - spread, 1 + spread);
        soldier.HoldRange = Math.Max(soldier.RetreatRange + soldier.StepTolerance,
            soldier.HoldRange * _random.NextFloat(1 - spread, 1 + spread));
        soldier.ApproachBias = _random.NextFloat(-soldier.ApproachSpread, soldier.ApproachSpread);
        if (soldier.Senses is { } senses)
        {
            _stepRange = Math.Max(_stepRange, Math.Max(senses.WalkingRange, senses.RunningRange));
            _counterfireRange = Math.Max(_counterfireRange, senses.CounterfireRange);
        }
        if (soldier.DeferEquipment)
            return;

        IssueOutfit(ent);
        PackExplosives(ent);
        ReadyEquipment(ent);
    }

    private void IssueOutfit(Entity<ExpeditionSoldierComponent> ent)
    {
        if (TryComp<ExpeditionScavengerComponent>(ent, out var scavenger))
            OutfitScavenger(ent, scavenger);
    }

    private void ReadyEquipment(Entity<ExpeditionSoldierComponent> ent)
    {
        PackEquipment(ent);
        ReadyVision(ent);
        if (ent.Comp.Assault != null)
            ExpeditionWeaponOperator.Watch(EntityManager, ent, ent.Comp);
    }

    private List<EntityCoordinates> SquadPositions(Entity<ExpeditionSquadSpawnerComponent> marker, TransformComponent xform)
    {
        var count = marker.Comp.Members.Count;
        if (count == 1)
            return [xform.Coordinates];
        if (xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var mapGrid))
            return [];

        var center = _transform.GetGridOrMapTilePosition(marker.Owner, xform);
        return ClearPositions(grid, mapGrid, center, count, marker.Comp.SpawnRadius, marker.Comp.Formation);
    }

    private List<EntityCoordinates> ClearPositions(EntityUid grid, MapGridComponent mapGrid, Vector2i center, int count, int radius,
        List<Vector2i>? formation = null, Vector2i? column = null)
    {
        var positions = new List<EntityCoordinates>(count);
        var preferred = formation?.Count == count ? new EntityCoordinates?[count] : null;
        var filled = 0;
        var pending = new Queue<(Vector2i Tile, int Steps)>();
        var visited = new HashSet<Vector2i> { center };
        var occupants = new HashSet<Entity<MobStateComponent>>();
        pending.Enqueue((center, 0));
        ReadOnlySpan<Vector2i> neighbors = column is { } direction
            ? [direction]
            : [new(1, 0), new(0, 1), new(-1, 0), new(0, -1)];
        while (filled < count && pending.TryDequeue(out var next))
        {
            var tile = _map.GetTileRef(grid, mapGrid, next.Tile);
            if (tile.Tile.IsEmpty || _turf.IsTileBlocked(tile, CollisionGroup.MobMask))
                continue;

            var coordinates = _turf.GetTileCenter(tile);
            var point = _transform.ToMapCoordinates(coordinates);
            occupants.Clear();
            _lookup.GetEntitiesIntersecting(point.MapId, Box2.UnitCentered.Translated(point.Position), occupants,
                LookupFlags.Dynamic | LookupFlags.Static);
            if (occupants.Count == 0 && !HasCryopod(next.Tile))
            {
                var index = preferred == null ? -1 : formation!.IndexOf(next.Tile - center);
                if (index >= 0)
                {
                    preferred![index] = coordinates;
                    filled++;
                }
                else if (positions.Count < count)
                {
                    positions.Add(coordinates);
                    if (preferred == null)
                        filled++;
                }
            }

            if (filled == count || next.Steps >= radius)
                continue;
            foreach (var offset in neighbors)
            {
                var neighbor = next.Tile + offset;
                if (visited.Contains(neighbor))
                    continue;
                var destination = _transform.ToMapCoordinates(_map.GridTileToLocal(grid, mapGrid, neighbor));
                if (_rays.CastRayClosest(point.MapId, point.Position, destination.Position - point.Position,
                        new QueryFilter { MaskBits = (int) CollisionGroup.MobMask }).Hit)
                    continue;
                visited.Add(neighbor);
                pending.Enqueue((neighbor, next.Steps + 1));
            }
        }
        if (column != null && filled < count)
            return ClearPositions(grid, mapGrid, center, count, radius, formation);
        if (preferred == null)
            return positions;
        var ordered = new List<EntityCoordinates>(count);
        var fallback = 0;
        foreach (var place in preferred)
        {
            if (place is { } point)
                ordered.Add(point);
            else if (fallback < positions.Count)
                ordered.Add(positions[fallback++]);
        }
        return ordered;

        bool HasCryopod(Vector2i tile)
        {
            foreach (var item in _map.GetAnchoredEntities(grid, mapGrid, tile))
            {
                if (HasComp<CryoSleepComponent>(item))
                    return true;
            }
            return false;
        }
    }

    internal async Task SpawnDistrictPatrol(EntityUid grid, MapGridComponent mapGrid, List<Vector2i> route,
        EntProtoId patrol, Func<Task> suspend)
    {
        var start = route[0];
        if (!TryComp<MapComponent>(grid, out var map) || !map.MapPaused ||
            !_prototypes.Index(patrol).TryComp<ExpeditionSquadSpawnerComponent>(out var marker, Factory) ||
            marker.Roam != null || marker.Members.Count < 2)
        {
            SpawnAtPosition(patrol, _map.GridTileToLocal(grid, mapGrid, start));
            return;
        }

        var stage = marker.KeepAwake && map.MapInitialized && !HasComp<SalvageExpeditionComponent>(grid);
        if (stage && !_preparedRecruit)
        {
            await PrepareRecruit(marker.Members[0], suspend);
            if (map.Deleted || mapGrid.Deleted || TerminatingOrDeleted(grid) || EntityManager.IsQueuedForDeletion(grid))
                return;
        }

        var formation = marker.Formation;
        Vector2i? column = null;
        if (stage && formation == null && marker.PatrolRange > 0)
        {
            var rear = route[^1] - start;
            var length = Math.Abs(rear.X) + Math.Abs(rear.Y);
            var spacing = Math.Min(marker.SpawnRadius, length) / (marker.Members.Count - 1);
            if (spacing > 0 && (rear.X == 0 || rear.Y == 0))
            {
                column = rear / length;
                var step = column.Value * spacing;
                formation = new List<Vector2i>(marker.Members.Count);
                for (var i = 0; i < marker.Members.Count; i++)
                    formation.Add(step * i);
            }
        }

        var positions = ClearPositions(grid, mapGrid, start, marker.Members.Count, marker.SpawnRadius, formation, column);
        if (positions.Count < marker.Members.Count)
            Log.Warning($"Only {positions.Count} clear positions for {patrol} at {start}.");

        ExpeditionSquad? squad = null;
        for (var i = 0; i < positions.Count; i++)
        {
            await suspend();
            if (map.Deleted || mapGrid.Deleted || TerminatingOrDeleted(grid) || EntityManager.IsQueuedForDeletion(grid))
                return;

            if (!stage || !map.MapPaused)
            {
                squad = SpawnMember(marker, i, positions[i], squad);
                if (squad == null)
                    return;
                continue;
            }

            var member = SpawnRecruit(marker.Members[i], positions[i]);
            try
            {
                await suspend();
                if (!CanIssueGear(grid, map, member))
                    break;
                IssueOutfit(member);

                await suspend();
                if (!CanIssueGear(grid, map, member))
                    break;
                PackExplosives(member);

                await suspend();
                if (!CanIssueGear(grid, map, member))
                    break;
                ReadyEquipment(member);
                member.Comp.DeferEquipment = false;
            }
            finally
            {
                if (member.Comp.DeferEquipment)
                {
                    member.Comp.DeferEquipment = false;
                    if (!TerminatingOrDeleted(member) && !ClaimedRecruit(member))
                        QueueDel(member);
                }
            }

            squad = Enlist(marker, i, member, squad);
            if (squad == null)
                return;
        }

        if (squad == null || TerminatingOrDeleted(grid) || EntityManager.IsQueuedForDeletion(grid))
            return;
        if (marker.GuardPost)
            squad.Patrol = new ExpeditionPatrol(grid, route, 0, 1) { Posts = positions };
        else if (marker.PatrolRange > 0)
            AssignPatrol(squad, grid, start, 1, marker.PatrolRange);
    }

    private bool ClaimedRecruit(EntityUid uid)
    {
        return HasComp<ActorComponent>(uid) || TryComp<MindContainerComponent>(uid, out var mind) && mind.HasMind;
    }

    private bool CanIssueGear(EntityUid grid, MapComponent map, Entity<ExpeditionSoldierComponent> member)
    {
        return !map.Deleted && map.MapPaused && !TerminatingOrDeleted(grid) && !EntityManager.IsQueuedForDeletion(grid) &&
               !member.Comp.Deleted && !TerminatingOrDeleted(member) && !EntityManager.IsQueuedForDeletion(member) &&
               Paused(member) && Transform(member).GridUid == grid && !ClaimedRecruit(member);
    }

    private Entity<ExpeditionSoldierComponent> SpawnRecruit(EntProtoId<ExpeditionSoldierComponent> prototype,
        EntityCoordinates position)
    {
        var point = _transform.ToMapCoordinates(position);
        var uid = EntityManager.CreateEntityUninitialized(prototype.Id, point,
            rotation: _transform.GetWorldRotation(position.EntityId));
        if (!TryComp<ExpeditionSoldierComponent>(uid, out var soldier))
        {
            Del(uid);
            throw new InvalidOperationException($"Missing {nameof(ExpeditionSoldierComponent)} on {prototype}");
        }

        soldier.DeferEquipment = true;
        EntityManager.InitializeAndStartEntity(uid, point.MapId);
        return (uid, soldier);
    }

    private void OnSpawnSquad(Entity<ExpeditionSquadSpawnerComponent> ent, ref MapInitEvent args)
    {
        var xform = Transform(ent);
        var positions = SquadPositions(ent, xform);
        if (positions.Count < ent.Comp.Members.Count)
            Log.Warning($"Only {positions.Count} clear squad positions at {ToPrettyString(ent)} for {ent.Comp.Members.Count} members.");
        var squad = SpawnSquad(ent.Comp, positions);
        if (squad != null && xform.GridUid is { } grid)
        {
            if (ent.Comp.Roam is { } settings)
            {
                var home = _transform.ToCoordinates(grid, _transform.GetMapCoordinates(xform));
                squad.Patrol = new ExpeditionPatrol(grid, [], 0, 1) { Roam = new ExpeditionRoam(home.Position, settings) };
            }
            else if (ent.Comp.PatrolRange > 0)
                AssignPatrol(squad, grid, _transform.GetGridOrMapTilePosition(ent.Owner, xform), 1, ent.Comp.PatrolRange);
        }

        QueueDel(ent);
    }

    internal ExpeditionSquad? SpawnPatrol(ExpeditionSquadSpawnerComponent marker, EntityUid grid, Vector2i center,
        Vector2 objective)
    {
        if (marker.Roam == null || !TryComp<MapGridComponent>(grid, out var mapGrid))
            return null;

        var positions = ClearPositions(grid, mapGrid, center, marker.Members.Count, marker.SpawnRadius, marker.Formation);
        if (positions.Count != marker.Members.Count)
            return null;

        var squad = SpawnSquad(marker, positions);
        if (squad != null)
            squad.Patrol = new ExpeditionPatrol(grid, [], 0, 1) { Roam = new ExpeditionRoam(objective, marker.Roam) };
        return squad;
    }

    private ExpeditionSquad? SpawnSquad(ExpeditionSquadSpawnerComponent marker, List<EntityCoordinates> positions)
    {
        ExpeditionSquad? squad = null;
        for (var i = 0; i < positions.Count; i++)
        {
            squad = SpawnMember(marker, i, positions[i], squad);
            if (squad == null)
                break;
        }
        return squad;
    }

    private ExpeditionSquad? SpawnMember(ExpeditionSquadSpawnerComponent marker, int index, EntityCoordinates position, ExpeditionSquad? squad)
    {
        var uid = SpawnAtPosition(marker.Members[index].Id, position);
        return Enlist(marker, index, (uid, Comp<ExpeditionSoldierComponent>(uid)), squad);
    }

    private ExpeditionSquad? Enlist(ExpeditionSquadSpawnerComponent marker, int index, Entity<ExpeditionSoldierComponent> member,
        ExpeditionSquad? squad)
    {
        var (uid, soldier) = member;
        if (squad == null)
        {
            var training = marker.Discipline == ExpeditionDiscipline.Random && soldier.Training.Count > 0
                ? soldier.Training[_random.Next(soldier.Training.Count)]
                : soldier.Training.Find(profile => profile.Discipline == marker.Discipline);
            if (training == null)
            {
                Log.Error($"Missing {marker.Discipline} training on {ToPrettyString(uid)}");
                QueueDel(uid);
                return null;
            }

            squad = new ExpeditionSquad(training, marker.Radios) { KeepAwake = marker.KeepAwake };
            if (marker.Languages is { Count: > 0 } languages)
                squad.Language = languages[_random.Next(languages.Count)];
        }

        if (squad.Language is { } language)
        {
            var speech = EntityManager.System<LanguageSystem>();
            speech.AddLanguage(uid, language);
            speech.SetLanguage(uid, language);
        }

        if (marker.Faction is { } faction)
        {
            _factions.ClearFactions(uid, dirty: false);
            _factions.AddFaction(uid, faction);
        }

        if (marker.Iff is { } iff)
            Equip(uid, iff, "neck");

        if (marker.Callsigns is { } callsigns && index < callsigns.Count)
            soldier.Callsign = callsigns[index];

        Join(uid, soldier, squad);
        return squad;
    }

    public void AssignPatrol(ExpeditionSquad squad, EntityUid grid, Vector2i start, int direction, float range = float.PositiveInfinity)
    {
        if (!TryComp<ExpeditionRoadsComponent>(grid, out var roads))
            return;

        List<Vector2i>? closest = null;
        var nearest = 0;
        var best = range * range;
        foreach (var route in roads.Routes)
        {
            for (var i = 0; i < route.Count; i++)
            {
                var distance = (route[i] - start).LengthSquared;
                if (distance > best)
                    continue;

                best = distance;
                closest = route;
                nearest = i;
            }
        }

        if (closest is { Count: > 1 })
            squad.Patrol = new ExpeditionPatrol(grid, closest, nearest, direction);
    }

    private void OnSpoke(EntityUid uid, ExpeditionSoldierComponent soldier, EntitySpokeEvent args)
    {
        if (uid == _speaking)
            _spoken = true;
    }

    public ExpeditionSquad Join(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionSquad? squad, Random random)
    {
        squad ??= new ExpeditionSquad(soldier.Training[random.Next(soldier.Training.Count)],
            random.NextDouble() < soldier.HeadsetChance);
        Join(uid, soldier, squad);
        return squad;
    }

    private void Join(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionSquad squad)
    {
        soldier.Squad = squad;
        squad.Members.Add(uid);
        if (squad.Radios)
            Equip(uid, soldier.Headset, "ears");
    }

    private void Equip(EntityUid uid, EntProtoId prototype, string slot)
    {
        if (_inventory.TryGetSlotEntity(uid, slot, out _))
            return;

        var item = SpawnAtPosition(prototype, Transform(uid).Coordinates);
        if (!_inventory.TryEquip(uid, item, slot, silent: true, force: true))
            QueueDel(item);
    }

    private bool HasRadio(EntityUid uid, RadioChannelPrototype channel, out EntityUid radio)
    {
        radio = default;
        if (!TryComp<WearingHeadsetComponent>(uid, out var wearer) ||
            !TryComp<HeadsetComponent>(wearer.Headset, out var headset) || !headset.Enabled || !headset.IsEquipped ||
            !TryComp<ActiveRadioComponent>(wearer.Headset, out var active) || !active.Channels.Contains(channel.ID))
            return false;

        radio = wearer.Headset;
        return true;
    }

    private bool CanSend(EntityUid uid, RadioChannelPrototype channel, out EntityUid radio)
    {
        if (!HasRadio(uid, channel, out radio))
            return false;

        var attempt = new RadioSendAttemptEvent(channel, radio, channel.Frequency);
        RaiseLocalEvent(ref attempt);
        RaiseLocalEvent(radio, ref attempt);
        return !attempt.Cancelled;
    }

    private bool CanReceive(EntityUid uid, EntityUid sender, RadioChannelPrototype channel)
    {
        if (!HasRadio(uid, channel, out var radio))
            return false;

        var attempt = new RadioReceiveAttemptEvent(channel, sender, radio);
        RaiseLocalEvent(ref attempt);
        RaiseLocalEvent(radio, ref attempt);
        return !attempt.Cancelled;
    }

    internal void MarkLane(ExpeditionSoldierComponent soldier, EntityUid target, EntityUid? sourceGrid, MapCoordinates report)
    {
        soldier.LaneTarget = target;
        if (soldier.SuppressionRounds <= 0 || sourceGrid is not { } grid ||
            Transform(grid).MapID != report.MapId)
            return;
        soldier.Lane = _transform.ToCoordinates(grid, report);
        soldier.SuppressUntil = _timing.CurTime + soldier.SuppressionTime;
        soldier.LaneRounds = soldier.SuppressionRounds;
    }

    public void Callout(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionCall call, MapCoordinates? position = null)
    {
        var now = _timing.CurTime;
        var maneuver = call is ExpeditionCall.Flank or ExpeditionCall.Advance;
        if (soldier.Squad is not { } squad || squad.Members.Count < 2 || _speaking.IsValid() ||
            (maneuver ? now < soldier.NextManeuver : now < soldier.NextCallout) ||
            (squad.Training.Discipline == ExpeditionDiscipline.PositionsOnly && call != ExpeditionCall.Contact) ||
            (maneuver && squad.Training.Discipline != ExpeditionDiscipline.Open) ||
            HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid))
            return;

        var lines = call switch
        {
            ExpeditionCall.Contact => soldier.ContactLines,
            ExpeditionCall.Reload => soldier.ReloadLines,
            ExpeditionCall.Blocked => soldier.BlockedLines,
            ExpeditionCall.Flank => soldier.FlankLines,
            ExpeditionCall.Advance => soldier.AdvanceLines,
            _ => throw new ArgumentOutOfRangeException(nameof(call)),
        };
        if (lines.Count == 0 || call == ExpeditionCall.Contact && position == null)
            return;

        var origin = _transform.GetMapCoordinates(uid);
        var channel = _prototypes.Index(soldier.RadioChannel);
        var transmitting = CanSend(uid, channel, out var radio);
        var whisper = false;
        _listeners.Clear();
        foreach (var member in squad.Members)
        {
            if (member == uid || !TryComp<ExpeditionSoldierComponent>(member, out var listener) ||
                listener.Squad != squad || HasComp<ActorComponent>(member) || !_mobs.IsAlive(member) ||
                Transform(member).MapID != origin.MapId)
                continue;

            var attempt = new ListenAttemptEvent(uid);
            RaiseLocalEvent(member, attempt);
            if (attempt.Cancelled)
                continue;

            if (transmitting && CanReceive(member, radio, channel))
            {
                whisper = true;
                _listeners.Add((listener, true));
            }
            else if (_interaction.InRangeUnobstructed(uid, member, ChatSystem.VoiceRange, CollisionGroup.Impassable))
            {
                var distance = (_transform.GetWorldPosition(member) - origin.Position).LengthSquared();
                _listeners.Add((listener, distance <= ChatSystem.WhisperClearRange * ChatSystem.WhisperClearRange));
            }
        }

        if (_listeners.Count == 0)
        {
            if (call == ExpeditionCall.Blocked)
                soldier.NextCallout = now + soldier.MoveInterval;
            return;
        }

        var index = _random.Next(lines.Count);
        if (soldier.LastCallout == lines[index])
            index = (index + 1) % lines.Count;
        var line = lines[index];
        var text = position is { } at
            ? Loc.GetString(line, ("direction", ContentLocalizationManager.FormatDirection((at.Position - origin.Position).GetDir()).ToLowerInvariant()))
            : Loc.GetString(line);
        if (soldier.Callsign is { } callsign)
            text = Loc.GetString("expedition-squad-transmission", ("callsign", Loc.GetString(callsign)), ("message", text));

        _speaking = uid;
        _spoken = false;
        try
        {
            _chat.TrySendInGameICMessage(uid, text, whisper ? InGameICChatType.Whisper : InGameICChatType.Speak,
                hideChat: false, hideLog: true, checkRadioPrefix: false);
        }
        finally
        {
            _speaking = default;
        }

        if (!_spoken)
        {
            _listeners.Clear();
            return;
        }

        Remember(soldier);
        foreach (var (listener, hearsWhisper) in _listeners)
        {
            if (whisper && !hearsWhisper)
                continue;

            Remember(listener);
            if (call == ExpeditionCall.Contact && position is { } report)
            {
                listener.FocusTarget = soldier.Contact;
                listener.Report = report;
                listener.Observer = origin;
                listener.ReportUntil = now + listener.ReportLifetime;
                if (!listener.Contact.IsValid() && !listener.Crossing && (listener.Pursuit == null || now >= listener.AlertUntil))
                {
                    listener.Pursuit = null;
                    listener.LastKnown = report;
                    listener.AssaultUntil = soldier.RequestedBreach && listener.ChargeItem.IsValid()
                        ? listener.ReportUntil : default;
                    MarkLane(listener, soldier.Contact, Transform(uid).GridUid, report);
                    if (listener.GrenadeItem.IsValid() && listener.Grenade?.CornerRadius > 0 &&
                        Transform(uid).GridUid is { } grid && report.MapId == origin.MapId)
                    {
                        listener.GrenadeContact = _transform.ToCoordinates(grid, report);
                        listener.GrenadeSeen = now;
                    }
                    listener.HeardOnly = false;
                    listener.HeardDoor = null;
                    listener.CheckDoorAt = default;
                    listener.LastDirection = default;
                    listener.AlertUntil = listener.ReportUntil;
                    listener.Search = ExpeditionSearch.None;
                }
            }
            else if (call == ExpeditionCall.Reload && listener.HoldUntil < soldier.ReloadEnd)
                listener.HoldUntil = soldier.ReloadEnd;
            else if (maneuver && listener.Assault == null && listener.HoldUntil < soldier.NextMove)
                listener.HoldUntil = soldier.NextMove;
        }

        _listeners.Clear();

        void Remember(ExpeditionSoldierComponent member)
        {
            member.LastCallout = line;
            if (maneuver)
                member.NextManeuver = now + member.ManeuverInterval;
            else
                member.NextCallout = now + member.CalloutInterval;
        }
    }
}

public enum ExpeditionCall : byte
{
    Contact,
    Reload,
    Blocked,
    Advance,
    Flank,
}
