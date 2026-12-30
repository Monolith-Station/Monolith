using System.Threading.Tasks;
using Content.Server.Chat.Managers;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server.Mind;
using Content.Server.Preferences.Managers;
using Content.Shared._Mono.CCVar;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.Buckle.Components;
using Content.Shared.GameTicking;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorCharacterCustodySystem : EntitySystem
{
    [Dependency] private MindSystem _mind = default!;
    [Dependency] private CharacterSnapshotSystem _snapshots = default!;
    [Dependency] private SectorPoiPersistenceSystem _poiPersistence = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private IServerPreferencesManager _prefs = default!;
    [Dependency] private ISharedPlayerManager _players = default!;
    [Dependency] private IChatManager _chat = default!;

    private HashSet<EntityUid> _reserved = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(Spawned);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(Cleanup);
        SubscribeLocalEvent<StoredBerthComponent, StrappedEvent>(OnBedStrapped);
        EntityManager.EntityDeleted += OnBodyDeleted;

        SubscribeNetworkEvent<CustodyStatusRequest>(Status);
        SubscribeNetworkEvent<CustodyChoice>(Choose);
    }

    public override void Shutdown()
    {
        EntityManager.EntityDeleted -= OnBodyDeleted;
        base.Shutdown();
    }

    private void OnBodyDeleted(Entity<MetaDataComponent> entity) => _active.Remove(entity.Owner);

    internal bool IsBodyReserved(EntityUid body) => _reserved.Contains(body);

    private void Notify(ICommonSession session, string key)
    {
        if (Connected(session))
            _chat.DispatchServerMessage(session, Loc.GetString(key));
    }

    private void EjectStored(EntityUid body, ICommonSession session, NetUserId user, EntityUid mind, int round,
        bool allowRespawn)
    {
        _active.Remove(body);
        if (!TerminatingOrDeleted(body) && !EntityManager.IsQueuedForDeletion(body))
            QueueDel(body);
        if (!TerminatingOrDeleted(mind))
            _mind.WipeMind(mind);
        if (allowRespawn && round == _ticker.RoundId && _ticker.RunLevel == GameRunLevel.InRound &&
            Connected(session) && session.AttachedEntity == null && _mind.GetMind(user) == null)
            _ticker.Respawn(session);
    }

    private async Task Store(Entity<StoredBerthComponent> berth, EntityUid body, ICommonSession session, ActiveCharacter character)
    {
        var key = character.Key;
        var user = session.UserId;
        if (Locked(user, key) || !Eligible(berth, body, session, character) ||
            !_mind.TryGetMind(body, out var mind, out var data) || data.UserId != user || data.OwnedEntity != body ||
            data.VisitingEntity != null || !_poiPersistence.CanUseBerth(berth.Owner, character.Company, out var site))
            return;

        var kind = berth.Comp.Kind;
        var berthOwner = berth.Owner;
        var berthKey = berth.Comp.BerthKey;
        if (berthKey == Guid.Empty)
        {
            berthKey = Guid.NewGuid();
            berth.Comp.BerthKey = berthKey;
        }
        if (!TryBegin(key, user, _poiPersistence.ServerId, site, character.Company, kind, body, out var token))
            return;

        var original = Transform(body).Coordinates;
        EntityCoordinates mapPosition = default;
        var failure = "strategic-sleep-failed";
        string? failedItem = null;
        HashSet<EntityUid> members = [];
        SectorCharacterCustody? attempt = null;
        var round = _ticker.RoundId;
        var detached = false;
        var buckled = false;
        var attempted = false;
        bool? committed = null;
        ReserveBody(body, token);

        void RollbackBody()
        {
            if (!detached || TerminatingOrDeleted(body) || EntityManager.IsQueuedForDeletion(body))
                return;
            try
            {
                if (original.IsValid(EntityManager))
                    _transform.SetCoordinates(body, original);
                else if (mapPosition.IsValid(EntityManager))
                    _transform.SetCoordinates(body, mapPosition);
                _snapshots.SetPaused(members, false);
                if (buckled && kind == "bed" && !TerminatingOrDeleted(berthOwner) &&
                    !EntityManager.IsQueuedForDeletion(berthOwner) &&
                    (!TryComp<BuckleComponent>(body, out var buckle) || !buckle.Buckled))
                    _buckle.TryBuckle(body, body, berthOwner, popup: false);
                if (!TerminatingOrDeleted(mind) && data.OwnedEntity == null && _mind.GetMind(body) == null)
                {
                    if (_mind.GetMind(user) == null)
                        _mind.SetUserId(mind, user);
                    _mind.TransferTo(mind, body, mind: data);
                    if (data.UserId == user && _players.TryGetSessionById(user, out var attached) &&
                        attached.AttachedEntity == body && !_ticker.UserHasJoinedGame(attached))
                        _ticker.FinishCustodyWake(attached);
                }
            }
            catch (Exception e)
            {
                Log.Error($"Character storage rollback failed: {e.GetType().Name}.");
            }
        }

        try
        {
            await _prefs.WaitForProfileWrites(user, default);
            if (_ticker.RoundId != round || !Connected(session))
                return;
            if (CheckSleep(berth, body, session, character, false) is { } block)
            {
                failure = block;
                return;
            }
            if (_mind.GetMind(body) != mind || !_mind.TryGetMind(body, out _, out var current) ||
                current.UserId != user || current.OwnedEntity != body || current.VisitingEntity != null)
                return;
            if (kind == "bed")
            {
                if (!_buckle.TryUnbuckle(body, body))
                {
                    failure = "strategic-sleep-unbuckle-failed";
                    return;
                }
                buckled = true;
            }

            var transform = Transform(body);
            original = transform.Coordinates;
            if (transform.MapUid is { } map)
                mapPosition = new EntityCoordinates(map, _transform.GetWorldPosition(transform));
            detached = true;
            _mind.TransferTo(mind, null, createGhost: false);
            _mind.SetUserId(mind, null);
            if (!TryComp(body, out MetaDataComponent? metadata) || metadata.EntityPaused || HasComp<ActorComponent>(body))
                return;
            if (!_snapshots.TryCapture(body, mind, character.Job, out var payload, out members, out var failedMember))
            {
                failure = "strategic-sleep-pack-failed";
                if (failedMember != body)
                    TryName(failedMember, out failedItem);
                return;
            }
            _transform.DetachEntity(body, transform);
            _snapshots.SetPaused(members, true);

            attempted = true;
            failure = "strategic-sleep-block-save";
            committed = await _poiPersistence.StoreOccupant(user, key, character.Company, character.ProfileCompany, berth, payload,
                () => _config.GetCVar(MonoCVars.SectorCharacterStorage) && !Invalidated(token) &&
                      round == _ticker.RoundId && _reserved.Contains(body) &&
                      !TerminatingOrDeleted(body) && !EntityManager.IsQueuedForDeletion(body) &&
                      !Transform(body).ParentUid.IsValid() && _mind.GetMind(body) == null &&
                      !TerminatingOrDeleted(mind) && data.UserId == null && data.OwnedEntity == null, out attempt);
        }
        catch (Exception e)
        {
            Log.Error($"Character storage failed: {e.GetType().Name}.");
        }
        finally
        {
            var eject = false;
            var allowRespawn = false;
            var failed = false;
            var pending = false;
            var retain = false;
            try
            {
                var invalidation = InvalidationFor(token);
                if (invalidation == InvalidationKind.Removed)
                {
                    if (!attempted || committed == false)
                    {
                        RollbackBody();
                        UnreserveBody(body);
                    }
                    else
                    {
                        Forget(user, key, token);
                        UnreserveBody(body);
                        eject = true;
                        allowRespawn = true;
                    }
                }
                else if (!attempted || committed == false)
                {
                    RollbackBody();
                    UnreserveBody(body);
                    failed = !Invalidated(token);
                }
                else
                {
                    var (ok, stored) = await ReadStored(user, key);
                    if (ok && committed == null && stored != null && (attempt == null ||
                        stored.Revision != attempt.Revision || stored.ServerId != attempt.ServerId ||
                        stored.PersistenceKey != site || stored.BerthKey != berthKey))
                    {
                        Log.Error("Stored character conflicts with the pending berth write.");
                        stored = null;
                    }
                    invalidation = InvalidationFor(token);
                    if (invalidation == InvalidationKind.Removed)
                    {
                        Forget(user, key, token);
                        UnreserveBody(body);
                        eject = true;
                        allowRespawn = true;
                    }
                    else if (invalidation == InvalidationKind.Cleanup)
                    {
                        if (ok && stored == null && committed == null)
                        {
                            RollbackBody();
                            UnreserveBody(body);
                        }
                        else
                        {
                            if (ok && stored != null)
                                Remember(user, key, stored, token);
                            else
                                Remember(user, key, Placeholder(key, _poiPersistence.ServerId, site, berthKey,
                                    character.Company, kind), token);
                            UnreserveBody(body);
                            eject = true;
                            allowRespawn = false;
                        }
                    }
                    else if (ok && stored != null)
                    {
                        Remember(user, key, stored, token);
                        UnreserveBody(body);
                        eject = true;
                        allowRespawn = true;
                    }
                    else if (committed == true)
                    {
                        Remember(user, key, Placeholder(key, _poiPersistence.ServerId, site, berthKey,
                            character.Company, kind), token);
                        UnreserveBody(body);
                        eject = true;
                        allowRespawn = true;
                    }
                    else if (ok)
                    {
                        RollbackBody();
                        UnreserveBody(body);
                        failed = true;
                    }
                    else
                    {
                        Remember(user, key, Placeholder(key, _poiPersistence.ServerId, site, berthKey,
                            character.Company, kind), token);
                        Retain(token);
                        retain = true;
                        pending = true;
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error($"Character storage reconciliation failed: {e.GetType().Name}.");
                var invalidation = InvalidationFor(token);
                eject = false;
                allowRespawn = false;
                failed = false;
                pending = false;
                retain = false;
                try
                {
                    if (!attempted || committed == false)
                    {
                        RollbackBody();
                        UnreserveBody(body);
                        failed = !Invalidated(token);
                    }
                    else if (invalidation == InvalidationKind.Removed)
                    {
                        Forget(user, key, token);
                        UnreserveBody(body);
                        eject = true;
                        allowRespawn = true;
                    }
                    else if (attempted && committed == null && invalidation == InvalidationKind.None)
                    {
                        Remember(user, key, Placeholder(key, _poiPersistence.ServerId, site, berthKey,
                            character.Company, kind), token);
                        Retain(token);
                        retain = true;
                        pending = true;
                    }
                    else
                    {
                        Remember(user, key, Placeholder(key, _poiPersistence.ServerId, site, berthKey,
                            character.Company, kind), token);
                        UnreserveBody(body);
                        eject = true;
                        allowRespawn = committed == true && invalidation != InvalidationKind.Cleanup;
                    }
                }
                catch (Exception fallback)
                {
                    Log.Error($"Character storage fallback failed: {fallback.GetType().Name}.");
                    UnreserveBody(body);
                    if (invalidation == InvalidationKind.Removed)
                    {
                        eject = true;
                        allowRespawn = true;
                    }
                    else if (attempted && committed == null && invalidation == InvalidationKind.None)
                    {
                        Retain(token);
                        retain = true;
                        pending = true;
                    }
                    else if (attempted && committed != false)
                    {
                        eject = true;
                        allowRespawn = committed == true && invalidation != InvalidationKind.Cleanup;
                    }
                    else
                    {
                        RollbackBody();
                        failed = !Invalidated(token);
                    }
                }
            }
            if (!Invalidated(token) && (pending || failed))
            {
                try
                {
                    if (!pending && !string.IsNullOrEmpty(failedItem) && Connected(session))
                        _chat.DispatchServerMessage(session, Loc.GetString("strategic-sleep-item-failed", ("item", failedItem)));
                    else
                        Notify(session, pending ? "strategic-sleep-pending" : failure);
                }
                catch (Exception e)
                {
                    Log.Error($"Character storage notification failed: {e.GetType().Name}.");
                }
            }
            if (retain)
                Retain(token);
            else
                Release(key, token);
            if (eject)
            {
                try
                {
                    EjectStored(body, session, user, mind, round, allowRespawn);
                }
                catch (Exception e)
                {
                    Log.Error($"Character storage ejection failed: {e.GetType().Name}.");
                    try
                    {
                        if (!TerminatingOrDeleted(mind))
                            _mind.WipeMind(mind);
                    }
                    catch (Exception inner)
                    {
                        Log.Error($"Character storage cleanup failed: {inner.GetType().Name}.");
                    }
                }
            }
        }
    }
}
