using System.Globalization;
using System.Linq;
using System.Numerics;
// Mono Start
using System.Threading.Tasks;
using Content.Server.Station.Systems;
using Content.Server._Mono.Sector.Persistence;
// Mono End
using Content.Server._Battlefield14.FactionTracking;
using Content.Server.Administration.Managers;
using Content.Server.Administration.Systems;
using Content.Server.GameTicking.Events;
using Content.Server.Ghost;
using Content.Server.Spawners.Components;
using Content.Server.Speech.Components;
using Content.Server.Station.Components;
using Content.Shared.Database;
using Content.Shared.GameTicking;
using Content.Shared.Mind;
using Content.Shared.Players;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Content.Shared.Roles.Jobs;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility;
using Content.Server._Corvax.Respawn;
using Content.Shared._Mono.CCVar; // Frontier

namespace Content.Server.GameTicking
{
    public sealed partial class GameTicker
    {
        [Dependency] private IAdminManager _adminManager = default!;
        [Dependency] private SharedJobSystem _jobs = default!;
        [Dependency] private AdminSystem _admin = default!;
        [Dependency] private RespawnSystem _respawn = default!; // Frontier

        public static readonly EntProtoId ObserverPrototypeName = "MobObserver";

        public static readonly EntProtoId AdminObserverPrototypeName = "AdminObserver";

        /// <summary>
        /// How many players have joined the round through normal methods.
        /// Useful for game rules to look at. Doesn't count observers, people in lobby, etc.
        /// </summary>
        public int PlayersJoinedRoundNormally;

        // Mainly to avoid allocations.
        private readonly List<EntityCoordinates> _possiblePositions = new();

        private List<EntityUid> GetSpawnableStations()
        {
            var spawnableStations = new List<EntityUid>();
            var query = EntityQueryEnumerator<StationJobsComponent, StationSpawningComponent>();
            while (query.MoveNext(out var uid, out _, out _))
            {
                spawnableStations.Add(uid);
            }

            return spawnableStations;
        }

        // Mono
        private async Task SpawnPlayers(List<ICommonSession> readyPlayers,
            Dictionary<NetUserId, HumanoidCharacterProfile> profiles,
            bool force, int generation)
        {
            var custody = EntityManager.System<SectorCharacterCustodySystem>();
            for (var i = readyPlayers.Count - 1; i >= 0; i--)
            {
                var player = readyPlayers[i];
                if (!profiles.TryGetValue(player.UserId, out var profile) || !custody.Locked(player.UserId, profile.CharacterKey))
                    continue;
                readyPlayers.RemoveAt(i);
                profiles.Remove(player.UserId);
                PlayerJoinLobby(player);
                _chatManager.DispatchServerMessage(player, Loc.GetString("strategic-return-lobby"));
            }

            // Allow game rules to spawn players by themselves if needed. (For example, nuke ops or wizard)
            RaiseLocalEvent(new RulePlayerSpawningEvent(readyPlayers, profiles, force));
            if (generation != _roundStartGeneration)
                return;

            var playerNetIds = readyPlayers.Select(o => o.UserId).ToHashSet();

            // RulePlayerSpawning feeds a readonlydictionary of profiles.
            // We need to take these players out of the pool of players available as they've been used.
            if (readyPlayers.Count != profiles.Count)
            {
                var toRemove = new RemQueue<NetUserId>();

                foreach (var (player, _) in profiles)
                {
                    if (playerNetIds.Contains(player))
                        continue;

                    toRemove.Add(player);
                }

                foreach (var player in toRemove)
                {
                    profiles.Remove(player);
                }
            }

            var spawnableStations = GetSpawnableStations();
            var assignedJobs = _stationJobs.AssignJobs(profiles, spawnableStations);

            _stationJobs.AssignOverflowJobs(ref assignedJobs, playerNetIds, profiles, spawnableStations);

            // Calculate extended access for stations.
            var stationJobCounts = spawnableStations.ToDictionary(e => e, _ => 0);
            foreach (var (netUser, (job, station)) in assignedJobs)
            {
                if (job == null)
                {
                    var playerSession = _playerManager.GetSessionById(netUser);
                    _chatManager.DispatchServerMessage(playerSession, Loc.GetString("job-not-available-wait-in-lobby"));
                }
                else
                {
                    stationJobCounts[station] += 1;
                }
            }

            _stationJobs.CalcExtendedAccess(stationJobCounts);

            // Spawn everybody in!
            var pending = new List<Task>();
            foreach (var (player, (job, station)) in assignedJobs)
            {
                if (generation != _roundStartGeneration)
                    break;
                if (job == null)
                    continue;

                SpawnPlayer(_playerManager.GetSessionById(player), profiles[player], station, job, false, pending: pending);
            }

            if (pending.Count > 0)
                await Task.WhenAll(pending);
            if (generation != _roundStartGeneration)
                return;

            RefreshLateJoinAllowed();
            if (generation != _roundStartGeneration)
                return;

            // Allow rules to add roles to players who have been spawned in. (For example, on-station traitors)
            RaiseLocalEvent(new RulePlayerJobsAssignedEvent(
                readyPlayers.Where(p => assignedJobs.ContainsKey(p.UserId) &&
                    _playerManager.TryGetSessionById(p.UserId, out var current) && current == p).ToArray(),
                profiles,
                force));
        }

        private void SpawnPlayer(ICommonSession player,
            EntityUid station,
            string? jobId = null,
            bool lateJoin = true,
            bool silent = false)
        {
            var character = GetPlayerProfile(player);

            var jobBans = _banManager.GetJobBans(player.UserId);
            if (jobBans == null || jobId != null && jobBans.Contains(jobId))
                return;

            if (jobId != null)
            {
                var ev = new IsJobAllowedEvent(player, new ProtoId<JobPrototype>(jobId));
                RaiseLocalEvent(ref ev);
                if (ev.Cancelled)
                    return;
            }

            SpawnPlayer(player, character, station, jobId, lateJoin, silent);
        }

        // Mono
        private HashSet<NetUserId> _pendingLoadouts = new();

        // Mono
        private void SpawnPlayer(ICommonSession player,
            HumanoidCharacterProfile character,
            EntityUid station,
            string? jobId = null,
            bool lateJoin = true,
            bool silent = false,
            List<Task>? pending = null)
        {
            // Can't spawn players with a dummy ticker!
            // Mono Start
            var custody = EntityManager.System<SectorCharacterCustodySystem>();
            if (DummyTicker || _pendingLoadouts.Contains(player.UserId) ||
                !custody.AllowSpawn(player, character.CharacterKey, station, jobId, out var alternate))
                return;
            // Mono End

            if (station == EntityUid.Invalid)
            {
                var stations = GetSpawnableStations();
                _robustRandom.Shuffle(stations);
                if (stations.Count == 0)
                    station = EntityUid.Invalid;
                else
                    station = stations[0];
            }

            if (lateJoin && DisallowLateJoin)
            {
                // Mono Start
                if (alternate != null)
                    return;
                // Mono End
                JoinAsObserver(player);
                return;
            }

            // We raise this event to allow other systems to handle spawning this player themselves. (e.g. late-join wizard, etc)
            var bev = new PlayerBeforeSpawnEvent(player, character, jobId, lateJoin, station);
            // Mono Start
            if (alternate == null)
                RaiseLocalEvent(bev);
            else
            {
                var failed = false;
                try
                {
                    RaiseLocalEvent(bev);
                }
                catch (Exception e)
                {
                    Log.Error($"Alternate spawn override failed: {e.GetType().Name}.");
                    failed = true;
                }
                var owner = _mind.GetMind(player.UserId);
                alternate.Spawned = player.AttachedEntity is { } attached && owner != null && _mind.GetMind(attached) == owner;
                if (alternate.Spawned)
                {
                    PlayerJoinGame(player, silent);
                    return;
                }
                if (failed || bev.Handled || owner != null)
                {
                    AbortAlternateSpawn(player, mind: player.AttachedEntity == null ? owner : null);
                    return;
                }
            }
            // Mono End

            // Do nothing, something else has handled spawning this player for us!
            if (bev.Handled)
            {
                PlayerJoinGame(player, silent);
                return;
            }

            // Figure out job restrictions
            var restrictedRoles = new HashSet<ProtoId<JobPrototype>>();
            var ev = new GetDisallowedJobsEvent(player, restrictedRoles);
            RaiseLocalEvent(ref ev);

            var jobBans = _banManager.GetJobBans(player.UserId);
            if (jobBans != null)
                restrictedRoles.UnionWith(jobBans);

            // Pick best job best on prefs.
            jobId ??= _stationJobs.PickBestAvailableJobWithPriority(station,
                character.JobPriorities,
                true,
                restrictedRoles);
            // If no job available, stay in lobby, or if no lobby spawn as observer
            if (jobId is null)
            {
                // Mono Start
                if (alternate != null)
                    return;
                // Mono End
                if (!LobbyEnabled)
                {
                    JoinAsObserver(player);
                }

                _chatManager.DispatchServerMessage(player,
                    Loc.GetString("game-ticker-player-no-jobs-available-when-joining"));
                return;
            }

            // Mono Start
            if (alternate == null)
                PlayerJoinGame(player, silent);
            // Mono End

            var data = player.ContentData();

            DebugTools.AssertNotNull(data);

            var newMind = _mind.CreateMind(data!.UserId, character.Name);
            _mind.SetUserId(newMind, data.UserId);

            var jobPrototype = _prototypeManager.Index<JobPrototype>(jobId);

            _playTimeTrackings.PlayerRolesChanged(player);

            // Delta-V: Add AlwaysUseSpawner.
            var spawnPointType = SpawnPointType.Unset;
            if (jobPrototype.AlwaysUseSpawner)
            {
                lateJoin = false;
                spawnPointType = SpawnPointType.Job;
            }

            var generation = _roundStartGeneration;
            // Mono Start
            var loadout = new RoundStartLoadout { SinglePayment = alternate != null };
            EntityUid? mobMaybe;
            try
            {
                mobMaybe = _stationSpawning.SpawnPlayerCharacterOnStation(station, jobId, character,
                    spawnPointType: spawnPointType, session: player, roundStart: loadout);
            }
            catch (Exception ex)
            {
                Log.Error($"Player spawn failed: {ex}");
                if (alternate != null)
                {
                    AbortAlternateSpawn(player, loadout.Mob, newMind.Owner);
                    return;
                }
                throw;
            }
            if (alternate != null && mobMaybe == null)
            {
                AbortAlternateSpawn(player, loadout.Mob, newMind.Owner);
                return;
            }
            // Mono End
            DebugTools.AssertNotNull(mobMaybe);
            var mob = mobMaybe!.Value;

            if (loadout.Mob == mob && loadout.Equip is { } equip)
            {
                bool CanFinish() => generation == _roundStartGeneration && (alternate == null || custody.Valid(alternate)) &&
                    !TerminatingOrDeleted(mob) && !EntityManager.IsQueuedForDeletion(mob) &&
                    !TerminatingOrDeleted(newMind.Owner) && !EntityManager.IsQueuedForDeletion(newMind.Owner) &&
                    newMind.Comp.UserId == player.UserId && newMind.Comp.OwnedEntity == null &&
                    _mind.GetMind(mob) == null && _mind.GetMind(player.UserId) == newMind.Owner &&
                    (!station.IsValid() || !TerminatingOrDeleted(station) && !EntityManager.IsQueuedForDeletion(station));

                async Task EquipPlayer()
                {
                    _pendingLoadouts.Add(player.UserId);
                    var reserved = false;
                    var finished = false;
                    try
                    {
                        if (pending == null && station.IsValid() &&
                            _stationJobs.TryGetJobSlot(station, jobPrototype, out var slots) && slots > 0)
                            reserved = _stationJobs.TryAdjustJobSlot(station, jobPrototype, -1);

                        await equip(CanFinish, () => finished = true);
                    }
                    finally
                    {
                        _pendingLoadouts.Remove(player.UserId);
                        if (reserved && generation == _roundStartGeneration && !TerminatingOrDeleted(station))
                            _stationJobs.TryAdjustJobSlot(station, jobPrototype, 1);
                        if (alternate != null && finished)
                            finished = CanFinish();
                        if (!finished && !TerminatingOrDeleted(mob) && !EntityManager.IsQueuedForDeletion(mob) &&
                            _mind.GetMind(mob) == null)
                            QueueDel(mob);
                        if (!finished && alternate != null && _mind.GetMind(player.UserId) == newMind.Owner &&
                            newMind.Comp.OwnedEntity == null)
                        {
                            _mind.WipeMind(newMind.Owner);
                            if (generation == _roundStartGeneration &&
                                _playerManager.TryGetSessionById(player.UserId, out var connected) && connected == player)
                                PlayerJoinLobby(player);
                        }
                    }

                    if (finished && (alternate != null || CanFinish()))
                        FinishSpawnSafe(player, character, station, jobId, jobPrototype, lateJoin, silent, newMind, mob, alternate);
                }

                if (alternate != null)
                    alternate.Equipment = EquipPlayer();
                else if (pending != null)
                    pending.Add(EquipPlayer());
                else
                    FinishLateJoin(EquipPlayer());
                return;
            }

            FinishSpawnSafe(player, character, station, jobId, jobPrototype, lateJoin, silent, newMind, mob, alternate);
        }

        // Mono
        private void AbortAlternateSpawn(ICommonSession player, EntityUid? mob = null, EntityUid? mind = null)
        {
            if (mind is { } mindId && _mind.GetMind(player.UserId) == mindId)
                _mind.WipeMind(mindId);
            if (mob is { } body && !TerminatingOrDeleted(body) && !EntityManager.IsQueuedForDeletion(body) &&
                _mind.GetMind(body) == null)
                QueueDel(body);
            if (_playerManager.TryGetSessionById(player.UserId, out var connected) && connected == player &&
                _playerGameStatuses.GetValueOrDefault(player.UserId) == PlayerGameStatus.JoinedGame)
                PlayerJoinLobby(player);
        }

        // Mono
        private void FinishSpawnSafe(ICommonSession player, HumanoidCharacterProfile character, EntityUid station,
            string jobId, JobPrototype jobPrototype, bool lateJoin, bool silent, Entity<MindComponent> newMind,
            EntityUid mob, SectorCharacterCustodySystem.Alternate? alternate)
        {
            if (alternate == null)
            {
                FinishPlayerSpawn(player, character, station, jobId, jobPrototype, lateJoin, silent, newMind, mob, null);
                return;
            }
            try
            {
                if (!EntityManager.System<SectorCharacterCustodySystem>().Valid(alternate))
                {
                    AbortAlternateSpawn(player, mob, newMind.Owner);
                    return;
                }
                FinishPlayerSpawn(player, character, station, jobId, jobPrototype, lateJoin, silent, newMind, mob, alternate);
            }
            catch (Exception ex)
            {
                Log.Error($"Alternate player spawn failed: {ex}");
                var spawned = !TerminatingOrDeleted(mob) && _mind.GetMind(mob) == newMind.Owner &&
                    newMind.Comp.OwnedEntity == mob && player.AttachedEntity == mob;
                alternate.Spawned = spawned;
                if (!spawned)
                    AbortAlternateSpawn(player, mob, newMind.Owner);
            }
        }

        // Mono
        private async void FinishLateJoin(Task equip)
        {
            try
            {
                await equip;
            }
            catch (Exception ex)
            {
                Log.Error($"Late join equipment failed: {ex}");
            }
        }

        // Mono
        private void FinishPlayerSpawn(ICommonSession player, HumanoidCharacterProfile character, EntityUid station,
            string jobId, JobPrototype jobPrototype, bool lateJoin, bool silent, Entity<MindComponent> newMind, EntityUid mob,
            SectorCharacterCustodySystem.Alternate? alternate)
        {
            _mind.TransferTo(newMind, mob);
            if (alternate != null)
            {
                if (newMind.Comp.OwnedEntity != mob || player.AttachedEntity != mob)
                {
                    alternate.Spawned = false;
                    AbortAlternateSpawn(player, mob, newMind.Owner);
                    return;
                }
                alternate.Spawned = true;
            }

            _roles.MindAddJobRole(newMind, silent: silent, jobPrototype:jobId);
            var jobName = _jobs.MindTryGetJobName(newMind);
            var connected = _playerManager.TryGetSessionById(player.UserId, out var current) && current == player;
            if (connected)
            {
                if (alternate != null) // Mono
                    PlayerJoinGame(player, silent); // Mono
                _admin.UpdatePlayerList(player);
            }

            if (lateJoin && !silent)
            {
                if (jobPrototype.JoinNotifyCrew)
                {
                    _chatSystem.DispatchStationAnnouncement(station,
                        Loc.GetString("latejoin-arrival-announcement-special",
                            ("character", MetaData(mob).EntityName),
                            ("entity", mob),
                            ("job", CultureInfo.CurrentCulture.TextInfo.ToTitleCase(jobName))),
                        Loc.GetString("latejoin-arrival-sender"),
                        playDefaultSound: false,
                        colorOverride: Color.Gold);
                }
                else
                {
                    _chatSystem.DispatchStationAnnouncement(station,
                        Loc.GetString("latejoin-arrival-announcement",
                            ("character", MetaData(mob).EntityName),
                            ("entity", mob),
                            ("job", CultureInfo.CurrentCulture.TextInfo.ToTitleCase(jobName))),
                        Loc.GetString("latejoin-arrival-sender"),
                        playDefaultSound: false);
                }
            }

            // who tf is perma oWo
            if (player.UserId == new Guid("{a0468231-b4b7-49a7-9ae6-561a7f615646}"))
            {
                EntityManager.AddComponent<OwOAccentComponent>(mob);
            }

            _stationJobs.TryAssignJob(station, jobPrototype, player.UserId);

            if (lateJoin)
            {
                _adminLogger.Add(LogType.LateJoin,
                    LogImpact.Medium,
                    $"Player {player.Name} late joined as {character.Name:characterName} on station {Name(station):stationName} with {ToPrettyString(mob):entity} as a {jobName:jobName}.");
            }
            else
            {
                _adminLogger.Add(LogType.RoundStartJoin,
                    LogImpact.Medium,
                    $"Player {player.Name} joined as {character.Name:characterName} on station {Name(station):stationName} with {ToPrettyString(mob):entity} as a {jobName:jobName}.");
            }

            // Make sure they're aware of extended access.
            if (connected && Comp<StationJobsComponent>(station).ExtendedAccess
                && (jobPrototype.ExtendedAccess.Count > 0 || jobPrototype.ExtendedAccessGroups.Count > 0))
            {
                _chatManager.DispatchServerMessage(player, Loc.GetString("job-greet-crew-shortages"));
            }

            if (connected && !silent && TryComp(station, out MetaDataComponent? metaData))
            {
                _chatManager.DispatchServerMessage(player,
                    Loc.GetString("job-greet-station-name", ("stationName", metaData.EntityName)));
            }

            // We raise this event directed to the mob, but also broadcast it so game rules can do something now.
            PlayersJoinedRoundNormally++;
            var aev = new PlayerSpawnCompleteEvent(mob,
                player,
                jobId,
                lateJoin,
                silent,
                PlayersJoinedRoundNormally,
                station,
                character);
            RaiseLocalEvent(mob, aev, true);
        }

        public void Respawn(ICommonSession player)
        {
            _mind.WipeMind(player);
            _adminLogger.Add(LogType.Respawn, LogImpact.Medium, $"Player {player} was respawned.");

            _respawn.Respawn(player); // Frontier: reset respawn

            if (LobbyEnabled)
                PlayerJoinLobby(player);
            else
                SpawnPlayer(player, EntityUid.Invalid);
        }

        /// <summary>
        /// Mono - Makes a player join into the game and spawn on a station.
        /// </summary>
        /// <param name="player">The player joining</param>
        /// <param name="station">The station they're spawning on</param>
        /// <param name="jobId">An optional job for them to spawn as</param>
        /// <param name="silent">Whether or not the player should be greeted upon joining</param>
        public void MakeJoinGame(ICommonSession player, EntityUid station, string? jobId = null, bool silent = false)
        {
            if (CanJoinStation(player, jobId))
                SpawnPlayer(player, station, jobId, silent: silent);
        }

        // Mono
        internal bool CanWake(ICommonSession player, string jobId, bool equipping = false)
        {
            if (DummyTicker || DisallowLateJoin || !equipping && _pendingLoadouts.Contains(player.UserId) ||
                !_prototypeManager.HasIndex<JobPrototype>(jobId) || !CanJoinStation(player, jobId) ||
                _banManager.GetJobBans(player.UserId) is not { } bans || bans.Contains(jobId))
                return false;
            var allowed = new IsJobAllowedEvent(player, new ProtoId<JobPrototype>(jobId));
            RaiseLocalEvent(ref allowed);
            if (allowed.Cancelled)
                return false;
            var restricted = new HashSet<ProtoId<JobPrototype>>();
            var restrictions = new GetDisallowedJobsEvent(player, restricted);
            RaiseLocalEvent(ref restrictions);
            return !restricted.Contains(jobId);
        }

        // Mono Start
        internal void FinishCustodyWake(ICommonSession player)
        {
            PlayerJoinGame(player);
            _playTimeTrackings.PlayerRolesChanged(player);
            _admin.UpdatePlayerList(player);
        }
        // Mono End

        // Mono
        private bool CanJoinStation(ICommonSession player, string? jobId)
        {
            if (!_playerGameStatuses.ContainsKey(player.UserId) || !_userDb.IsLoadComplete(player))
                return false;
            // Mono/BF14 start
            if (jobId != null)
            {
                var factionTracking = EntityManager.System<FactionTrackingSystem>();
                if (CurrentPreset is { AutobalancerEnabled: true } && _cfg.GetCVar(MonoCVars.AutobalanceEnabled) && _jobs.TryGetDepartment(jobId, out var dept))
                {
                    string? faction = null;
                    if (FactionTrackingSystem.BluforDepartments.Contains(dept.ID))
                        faction = "blufor";
                    else if (FactionTrackingSystem.RedforDepartments.Contains(dept.ID))
                        faction = "redfor";

                    if (faction != null && factionTracking.IsFactionOverpopulated(faction, this))
                    {
                        _chatManager.DispatchServerMessage(player, Loc.GetString("autobalance-team-full"));
                        return false;
                    }
                }
            }
            // Mono/BF14 end
            return true;
        }

        /// <summary>
        /// Causes the given player to join the current game as observer ghost. See also <see cref="SpawnObserver"/>
        /// </summary>
        public void JoinAsObserver(ICommonSession player)
        {
            // Can't spawn players with a dummy ticker!
            if (DummyTicker)
                return;

            PlayerJoinGame(player);
            SpawnObserver(player);
        }

        /// <summary>
        /// Spawns an observer ghost and attaches the given player to it. If the player does not yet have a mind, the
        /// player is given a new mind with the observer role. Otherwise, the current mind is transferred to the ghost.
        /// </summary>
        public void SpawnObserver(ICommonSession player)
        {
            if (DummyTicker)
                return;

            var makeObserver = false;
            Entity<MindComponent?>? mind = player.GetMind();
            if (mind == null)
            {
                var name = GetPlayerProfile(player).Name;
                var (mindId, mindComp) = _mind.CreateMind(player.UserId, name);
                mind = (mindId, mindComp);
                _mind.SetUserId(mind.Value, player.UserId);
                makeObserver = true;
            }

            var ghost = _ghost.SpawnGhost(mind.Value);
            if (makeObserver)
                _roles.MindAddRole(mind.Value, "MindRoleObserver");

            _adminLogger.Add(LogType.LateJoin,
                LogImpact.Low,
                $"{player.Name} late joined the round as an Observer with {ToPrettyString(ghost):entity}.");
        }

        #region Spawn Points

        public EntityCoordinates GetObserverSpawnPoint()
        {
            _possiblePositions.Clear();
            var spawnPointQuery = EntityManager.EntityQueryEnumerator<SpawnPointComponent, TransformComponent>();
            while (spawnPointQuery.MoveNext(out var uid, out var point, out var transform))
            {
                if (point.SpawnType != SpawnPointType.Observer
                   || TerminatingOrDeleted(uid)
                   || transform.MapUid == null
                   || TerminatingOrDeleted(transform.MapUid.Value))
                {
                    continue;
                }

                _possiblePositions.Add(transform.Coordinates);
            }

            var metaQuery = GetEntityQuery<MetaDataComponent>();

            // Fallback to a random grid.
            if (_possiblePositions.Count == 0)
            {
                var query = AllEntityQuery<MapGridComponent>();
                while (query.MoveNext(out var uid, out var grid))
                {
                    if (!metaQuery.TryGetComponent(uid, out var meta) || meta.EntityPaused || TerminatingOrDeleted(uid))
                    {
                        continue;
                    }

                    _possiblePositions.Add(new EntityCoordinates(uid, Vector2.Zero));
                }
            }

            if (_possiblePositions.Count != 0)
            {
                // TODO: This is just here for the eye lerping.
                // Ideally engine would just spawn them on grid directly I guess? Right now grid traversal is handling it during
                // update which means we need to add a hack somewhere around it.
                var spawn = _robustRandom.Pick(_possiblePositions);
                var toMap = _transform.ToMapCoordinates(spawn);

                if (_map.TryFindGridAt(toMap, out var gridUid, out _))
                {
                    var gridXform = Transform(gridUid);

                    return new EntityCoordinates(gridUid, Vector2.Transform(toMap.Position, _transform.GetInvWorldMatrix(gridXform)));
                }

                return spawn;
            }

            if (_map.TryGetMap(DefaultMap, out var defaultMapUid))
            {
                var mapUid = defaultMapUid.Value;
                if (!TerminatingOrDeleted(mapUid))
                    return new EntityCoordinates(mapUid, Vector2.Zero);
            }

            // Just pick a point at this point I guess.
            foreach (var map in _map.GetAllMapIds())
            {
                var mapUid = _map.GetMap(map);

                if (!metaQuery.TryGetComponent(mapUid, out var meta)
                    || meta.EntityPaused
                    || TerminatingOrDeleted(mapUid))
                {
                    continue;
                }

                return new EntityCoordinates(mapUid, Vector2.Zero);
            }

            // AAAAAAAAAAAAA
            // This should be an error, if it didn't cause tests to start erroring when they delete a player.
            _sawmill.Warning("Found no observer spawn points!");
            return EntityCoordinates.Invalid;
        }

        #endregion
    }
}
