using System.Threading.Tasks;
using Content.Server.Chat.Managers;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server.Mind;
using Content.Server.Preferences.Managers;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.GameTicking;
using Content.Shared.Verbs;
using Robust.Shared.Player;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorCharacterCustodySystem : EntitySystem
{
    [Dependency] private MindSystem _mind = default!;
    [Dependency] private MetaDataSystem _metaData = default!;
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

        SubscribeNetworkEvent<CustodyStatusRequest>(Status);
        SubscribeNetworkEvent<CustodyChoice>(Choose);
    }

    internal bool IsBodyReserved(EntityUid body) => _reserved.Contains(body);

    private void Notify(ICommonSession session, string key)
    {
        if (Connected(session))
            _chat.DispatchServerMessage(session, Loc.GetString(key));
    }

    private async Task Store(Entity<StoredBerthComponent> berth, EntityUid body, ICommonSession session, ActiveCharacter character)
    {
        var key = character.Key;
        var user = session.UserId;
        if (Locked(user, key) || !Eligible(berth, body, session, character) ||
            !_mind.TryGetMind(body, out var mind, out var data) || data.UserId != user || data.OwnedEntity != body ||
            data.VisitingEntity != null || !_pending.Add(key))
            return;

        var original = Transform(body).Coordinates;
        var round = _ticker.RoundId;
        var detached = false;
        bool? committed = false;
        _reserved.Add(body);
        try
        {
            await _prefs.WaitForProfileWrites(user, default);
            if (_ticker.RoundId != round || !Eligible(berth, body, session, character) || _mind.GetMind(body) != mind ||
                berth.Comp.Kind == "bed" && !_buckle.TryUnbuckle(body, body))
                return;

            original = Transform(body).Coordinates;
            detached = true;
            _mind.TransferTo(mind, null, createGhost: false);
            if (!_poiPersistence.TryPackBody(body, character.Job, out var payload))
                return;
            _transform.DetachEntity(body, Transform(body));
            _metaData.SetEntityPaused(body, true);

            committed = await _poiPersistence.StoreOccupant(user, key, character.Company, berth, payload,
                () => _reserved.Contains(body) && round == _ticker.RoundId && !TerminatingOrDeleted(body) &&
                      !Transform(body).ParentUid.IsValid() && _mind.GetMind(body) == null && _mind.GetMind(user) == mind);
            if (committed == false)
                return;

            var definite = committed == true;
            committed = null;
            var stored = await _db.GetStoredCharacterAsync(user, key);
            if (!definite && stored == null)
                return;
            committed = true;
            _revision++;
            if (stored != null && _stored.TryGetValue(user, out var entries))
                entries[key] = stored;
            _active.Remove(body);
            if (!TerminatingOrDeleted(body))
                QueueDel(body);
            if (round == _ticker.RoundId && _mind.GetMind(user) == mind)
            {
                if (_players.TryGetSessionById(user, out var current))
                    _ticker.Respawn(current);
                else
                    _mind.WipeMind(mind);
            }
        }
        catch (Exception e)
        {
            Log.Error($"Character storage failed: {e.GetType().Name}.");
        }
        finally
        {
            if (committed != null)
            {
                _reserved.Remove(body);
                _pending.Remove(key);
            }
            if (committed == false && detached && !TerminatingOrDeleted(body))
            {
                if (original.IsValid(EntityManager))
                    _transform.SetCoordinates(body, original);
                _metaData.SetEntityPaused(body, false);
                if (!TerminatingOrDeleted(mind) && data.OwnedEntity == null && _mind.GetMind(body) == null)
                    _mind.TransferTo(mind, body);
            }
            if (committed != true)
                Notify(session, committed == null ? "strategic-sleep-pending" : "strategic-sleep-failed");
        }
    }
}
