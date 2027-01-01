using System.Diagnostics.CodeAnalysis;
// Mono Start
using Content.Server._Mono.Drone.Components;
using Content.Server._Mono.Expeditions;
// Mono End
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.Salvage.Expeditions; // Mono
using Content.Shared.CCVar;
using Content.Shared.Ghost;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC;
using Content.Shared.NPC.Systems;
using Prometheus;
using Robust.Server.GameObjects;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Physics.Components; // Mono
using Robust.Shared.Player;

namespace Content.Server.NPC.Systems
{
    /// <summary>
    ///     Handles NPCs running every tick.
    /// </summary>
    public sealed partial class NPCSystem : EntitySystem
    {
        private static readonly Gauge ActiveGauge = Metrics.CreateGauge(
            "npc_active_count",
            "Amount of NPCs that are actively processing");

        [Dependency] private IConfigurationManager _configurationManager = default!;
        [Dependency] private HTNSystem _htn = default!;
        [Dependency] private MobStateSystem _mobState = default!;
        [Dependency] private NPCSteeringSystem _steering = default!;
        [Dependency] private SharedTransformSystem _transform = default!;
        [Dependency] private IPlayerManager _playerManager = default!;
        [Dependency] private Robust.Shared.Timing.IGameTiming _timing = default!; // Mono

        /// <summary>
        /// Whether any NPCs are allowed to run at all.
        /// </summary>
        public bool Enabled { get; set; } = true;

        [Dependency] private NPCCombatSystem _combat = default!; // Mono

        private int _maxUpdates;

        private int _count;

        private bool _pauseWhenNoPlayersInRange;
        private float _playerPauseDistance;
        private float _playerDistanceCheckTimer;
        private const float PlayerDistanceCheckInterval = 2.0f; // Check every 2 seconds

        /// <inheritdoc />
        public override void Initialize()
        {
            base.Initialize();

            Subs.CVar(_configurationManager, CCVars.NPCEnabled, value => Enabled = value, true);
            Subs.CVar(_configurationManager, CCVars.NPCMaxUpdates, obj => _maxUpdates = obj, true);
            Subs.CVar(_configurationManager, CCVars.NPCPauseWhenNoPlayersInRange, value => _pauseWhenNoPlayersInRange = value, true);
            Subs.CVar(_configurationManager, CCVars.NPCPlayerPauseDistance, value => _playerPauseDistance = value, true);
        }

        public void OnPlayerNPCAttach(EntityUid uid, HTNComponent component, PlayerAttachedEvent args)
        {
            SleepNPC(uid, component);
        }

        public void OnPlayerNPCDetach(EntityUid uid, HTNComponent component, PlayerDetachedEvent args)
        {
            if (_mobState.IsIncapacitated(uid) || TerminatingOrDeleted(uid))
                return;

            // This NPC has an attached mind, so it should not wake up.
            if (TryComp<MindContainerComponent>(uid, out var mindContainer) && mindContainer.HasMind)
                return;

            WakeNPC(uid, component);
        }

        public void OnNPCMapInit(EntityUid uid, HTNComponent component, MapInitEvent args)
        {
            component.Blackboard.SetValue(NPCBlackboard.Owner, uid);
            WakeNPC(uid, component);
        }

        public void OnNPCShutdown(EntityUid uid, HTNComponent component, ComponentShutdown args)
        {
            SleepNPC(uid, component);
        }

        /// <summary>
        /// Is the NPC awake and updating?
        /// </summary>
        public bool IsAwake(EntityUid uid, HTNComponent component, ActiveNPCComponent? active = null)
        {
            return Resolve(uid, ref active, false);
        }

        public bool TryGetNpc(EntityUid uid, [NotNullWhen(true)] out NPCComponent? component)
        {
            // If you add your own NPC components then add them here.

            if (TryComp<HTNComponent>(uid, out var htn))
            {
                component = htn;
                return true;
            }

            component = null;
            return false;
        }

        /// <summary>
        /// Allows the NPC to actively be updated.
        /// </summary>
        public void WakeNPC(EntityUid uid, HTNComponent? component = null)
        {
            if (HasComp<DroneBerthingComponent>(uid) || !Resolve(uid, ref component, false)) // Mono
            {
                return;
            }

            Log.Debug($"Waking {ToPrettyString(uid)}");
            EnsureComp<ActiveNPCComponent>(uid);
        }

        public void SleepNPC(EntityUid uid, HTNComponent? component = null)
        {
            if (!Resolve(uid, ref component, false))
            {
                return;
            }

            // Don't bother with an event
            if (TryComp<HTNComponent>(uid, out var htn))
            {
                // Mono Start
                if (HasComp<ExpeditionSoldierComponent>(uid))
                    _htn.InterruptPlan(htn);
                else if (htn.Plan != null)
                // Mono End
                {
                    var currentOperator = htn.Plan.CurrentOperator;
                    _htn.ShutdownTask(currentOperator, htn.Blackboard, HTNOperatorStatus.Failed);
                    _htn.ShutdownPlan(htn);
                    htn.Plan = null;
                }
            }

            Log.Debug($"Sleeping {ToPrettyString(uid)}");
            RemComp<ActiveNPCComponent>(uid);
        }

        /// <inheritdoc />
        public override void Update(float frameTime)
        {
            base.Update(frameTime);

            if (!Enabled)
                return;

            // Check player distances periodically to pause/unpause NPCs.
            if (_pauseWhenNoPlayersInRange)
            {
                _playerDistanceCheckTimer += frameTime;
                if (_playerDistanceCheckTimer >= PlayerDistanceCheckInterval)
                {
                    _playerDistanceCheckTimer = 0f;
                    CheckPlayerDistancesAndPauseNPCs();
                }
            }

            // Add your system here.
            _htn.UpdateNPC(ref _count, _maxUpdates, frameTime);

            ActiveGauge.Set(Count<ActiveNPCComponent>());
        }

        private void CheckPlayerDistancesAndPauseNPCs()
        {
            // Get all NPCs with HTN components (both active and inactive).
            var npcQuery = EntityQueryEnumerator<HTNComponent, TransformComponent>();

            while (npcQuery.MoveNext(out var npcUid, out var htn, out var npcTransform))
            {
                if (htn.IgnorePlayerDistance || HasComp<DroneBerthingComponent>(npcUid)) // Mono
                    continue;

                // Skip NPCs that are players or have minds.
                if (HasComp<ActorComponent>(npcUid) ||
                    (TryComp<MindContainerComponent>(npcUid, out var mindContainer) && mindContainer.HasMind))
                    continue;

                // Skip dead or incapacitated NPCs.
                if (_mobState.IsIncapacitated(npcUid))
                    continue;

                // Mono Start
                if (npcTransform.GridUid is { } grid &&
                    (HasComp<SalvageExpeditionComponent>(grid) ||
                     TryComp<ExpeditionSoldierComponent>(npcUid, out var guard) &&
                     (guard.StairAwakeUntil > _timing.CurTime &&
                      (guard.Crossing || guard.Pursuit != null || guard.ReturnStairs is { Count: > 0 }) ||
                      guard.Squad is { } squad && (squad.KeepAwake || grid == npcTransform.MapUid && squad.Patrol?.Grid == grid))))
                {
                    if (!IsAwake(npcUid, htn))
                        WakeNPC(npcUid, htn);
                    continue;
                }

                // Mono End
                var npcCoords = npcTransform.Coordinates;
                var hasNearbyPlayer = false;

                var minDistance = htn.SleepPlayerCheckRangeOverride ?? _playerPauseDistance; // Mono
                // Mono
                if (htn.SleepMaxGridSpeed is { } ms
                    && TryComp<PhysicsComponent>(npcTransform.GridUid, out var gridBody)
                    && gridBody.LinearVelocity.Length() > ms
                    )
                    hasNearbyPlayer = true;

                // Check distance to all players.
                if (!hasNearbyPlayer)
                {
                    var allPlayerData = _playerManager.GetAllPlayerData();
                    foreach (var playerData in allPlayerData)
                    {
                        var exists = _playerManager.TryGetSessionById(playerData.UserId, out var session);

                        if (!exists || session == null
                            || session.AttachedEntity is not { Valid: true } playerEnt
                            || HasComp<GhostComponent>(playerEnt)
                            || TryComp<MobStateComponent>(playerEnt, out var state) && state.CurrentState != MobState.Alive)
                            continue;

                        var playerCoords = Transform(playerEnt).Coordinates;

                        // Mono Start
                        if (npcCoords.TryDistance(EntityManager, playerCoords, out var distance)
                            ? distance <= minDistance
                            : _combat.NearbyDeckShooter(npcUid, npcTransform, Transform(playerEnt), minDistance))
                        // Mono End
                        {
                            hasNearbyPlayer = true;
                            break;
                        }
                    }
                }

                var isAwake = IsAwake(npcUid, htn);

                if (!hasNearbyPlayer)
                {
                    // No players in range, sleep the NPC if it's awake.
                    if (isAwake)
                    {
                        SleepNPC(npcUid, htn);
                    }
                }
                else
                {
                    // Player is in range, wake the NPC if it's asleep.
                    if (!isAwake)
                    {
                        WakeNPC(npcUid, htn);
                    }
                }
            }
        }

        public void OnMobStateChange(EntityUid uid, HTNComponent component, MobStateChangedEvent args)
        {
            if (HasComp<ActorComponent>(uid))
                return;

            switch (args.NewMobState)
            {
                case MobState.Alive:
                    WakeNPC(uid, component);
                    break;
                case MobState.Critical:
                case MobState.Dead:
                    SleepNPC(uid, component);
                    break;
            }
        }
    }
}
