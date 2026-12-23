using System.Threading.Tasks;
using Content.Server.Administration.Managers;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server.Station.Systems;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.CCVar;
using Content.Shared.Preferences;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorCharacterCustodySystem
{
    [Dependency] private StationJobsSystem _jobs = default!;
    [Dependency] private Content.Shared.Roles.SharedRoleSystem _roles = default!;
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IConfigurationManager _config = default!;

    private sealed record Offer(ICommonSession Session, StoredCharacter Stored, int Round, Guid Ticket,
        SectorPoiPersistenceSystem.ReturnBerth? Berth);

    internal sealed class Alternate(ICommonSession session, CharacterClaim claim, EntityUid station, string job)
    {
        public ICommonSession Session = session;
        public CharacterClaim Claim = claim;
        public EntityUid Station = station;
        public string Job = job;
        public bool Started;
        public bool Spawned;
        public Task? Equipment;
    }

    private Dictionary<NetUserId, Offer> _offers = new();
    private Dictionary<NetUserId, Alternate> _alternates = new();

    private bool InLobby(ICommonSession session) => Connected(session) && _ticker.RunLevel == GameRunLevel.InRound &&
        !_ticker.DisallowLateJoin && _ticker.PlayerGameStatuses.ContainsKey(session.UserId) &&
        !_ticker.UserHasJoinedGame(session) && session.AttachedEntity == null && _prefs.HavePreferencesLoaded(session);

    private bool Current(ICommonSession session, StoredCharacter stored, int round) =>
        Connected(session) && round == _ticker.RoundId && _ticker.RunLevel == GameRunLevel.InRound &&
        _poiPersistence.CanAccessStorage(stored.PersistenceKey, stored.ServerId) &&
        _stored.TryGetValue(session.UserId, out var entries) && entries.GetValueOrDefault(stored.CharacterKey) == stored &&
        _prefs.TryGetCachedPreferences(session.UserId, out var prefs) &&
        prefs.SelectedCharacter is HumanoidCharacterProfile profile && profile.CharacterKey == stored.CharacterKey &&
        profile.Company == stored.CompanyId;

    private void Status(CustodyStatusRequest message, EntitySessionEventArgs args)
    {
        var session = args.SenderSession;
        if (!InLobby(session))
            return;
        var user = session.UserId;
        _offers.Remove(user);
        var profile = _ticker.GetPlayerProfile(session);
        var key = profile.CharacterKey;
        if (!Locked(user, key))
        {
            RaiseNetworkEvent(new CustodyStatus(default, null, false), session.Channel);
            return;
        }
        if (!_pending.Contains(key) && _stored.TryGetValue(user, out var entries) && entries.TryGetValue(key, out var stored) &&
            stored.State == "stored" && stored.PayloadVersion == 1 && Current(session, stored, _ticker.RoundId))
        {
            var berth = _poiPersistence.FindReturnBerth(stored);
            if (berth != null && !Available(berth))
                berth = null;
            var offer = new Offer(session, stored, _ticker.RoundId, Guid.NewGuid(), berth);
            _offers[user] = offer;
            RaiseNetworkEvent(new CustodyStatus(offer.Ticket, berth == null ? null : Name(berth.Grid), false), session.Channel);
            return;
        }
        RaiseNetworkEvent(new CustodyStatus(default, null, true), session.Channel);
    }

    private void Choose(CustodyChoice message, EntitySessionEventArgs args)
    {
        var session = args.SenderSession;
        if (!_offers.TryGetValue(session.UserId, out var offer) || offer.Ticket != message.Ticket || offer.Session != session)
            return;
        _offers.Remove(session.UserId);
        if (!InLobby(session) || !Current(session, offer.Stored, offer.Round) ||
            message.Job == null && offer.Berth == null || message.Job is { Length: 0 or > 128 } ||
            !_pending.Add(offer.Stored.CharacterKey))
            return;
        _ = Redeem(offer, message);
    }

    internal bool AllowSpawn(ICommonSession session, Guid key, EntityUid station, string? job, out Alternate? alternate)
    {
        alternate = null;
        if (!_alternates.TryGetValue(session.UserId, out var pending))
            return !Locked(session.UserId, key);
        if (pending.Started || pending.Session != session || pending.Claim.Character.CharacterKey != key ||
            station != pending.Station || job != pending.Job || !Valid(pending))
            return false;
        pending.Started = true;
        alternate = pending;
        return true;
    }

    internal bool Valid(Alternate alternate) => Current(alternate.Session, alternate.Claim.Character, alternate.Claim.Round);

    private bool Available(SectorPoiPersistenceSystem.ReturnBerth target) =>
        (!TryComp<Content.Shared.Buckle.Components.StrapComponent>(target.Berth, out var seat) || seat.BuckledEntities.Count == 0) &&
        (!TryComp<Content.Server._NF.CryoSleep.CryoSleepComponent>(target.Berth, out var pod) || pod.BodyContainer.ContainedEntity == null);

    private async Task Redeem(Offer offer, CustodyChoice choice)
    {
        var (session, stored, round, _, berth) = offer;
        var user = session.UserId;
        var key = stored.CharacterKey;
        var claim = new CharacterClaim(user, stored, Guid.NewGuid(), round);
        var claimed = false;
        var handed = false;
        var delivered = false;
        var finished = false;
        EntityUid body = default;
        Alternate? alternate = null;
        try
        {
            await _prefs.WaitForProfileWrites(user, default);
            if (!InLobby(session) || !Current(session, stored, round))
                return;
            var payload = await _db.ClaimCharacterAsync(claim);
            if (payload == null)
                return;
            claimed = true;
            if (!InLobby(session) || !Current(session, stored, round))
                return;
            if (_admins.IsAdmin(session) && _config.GetCVar(CCVars.AdminDeadminOnJoin))
                _admins.DeAdmin(session);

            var originalJob = string.Empty;
            if (choice.Job is { } job)
            {
                var station = GetEntity(choice.Station);
                if (!HasComp<Content.Server.Station.Components.StationJobsComponent>(station) || TerminatingOrDeleted(station) ||
                    !_jobs.TryGetJobSlot(station, job, out var slots) || slots is <= 0 || !_ticker.CanWake(session, job))
                    return;
                alternate = new Alternate(session, claim, station, job);
                _alternates.Add(user, alternate);
                _ticker.MakeJoinGame(session, station, job);
                if (alternate.Equipment != null)
                    await alternate.Equipment;
                if (!alternate.Spawned)
                    return;
                delivered = true;
                if (!await _db.AdvanceClaimAsync(claim, ClaimStep.Handoff))
                    return;
            }
            else
            {
                if (berth == null || !_poiPersistence.IsCurrentBerth(stored, berth) || !Available(berth) ||
                    _mind.GetMind(user) != null || !_poiPersistence.TryStageBody(payload, out body, out originalJob))
                    return;
                _metaData.SetEntityPaused(body, true);
                bool Ready() => InLobby(session) && Current(session, stored, round) &&
                    _poiPersistence.IsCurrentBerth(stored, berth) && Available(berth) &&
                    !TerminatingOrDeleted(body) && !EntityManager.IsQueuedForDeletion(body) &&
                    _mind.GetMind(user) == null && _ticker.CanWake(session, originalJob);

                void Deliver()
                {
                    handed = true;
                    var profile = _ticker.GetPlayerProfile(session);
                    var mind = _mind.CreateMind(user, profile.Name);
                    _mind.SetUserId(mind, user);
                    _transform.SetCoordinates(body, Transform(berth.Berth).Coordinates);
                    _metaData.SetEntityPaused(body, false);
                    _mind.TransferTo(mind, body);
                    if (_mind.GetMind(body) != mind.Owner)
                        return;
                    delivered = true;
                    _roles.MindAddJobRole(mind, silent: true, jobPrototype: originalJob);
                    Bind(body, user, profile, originalJob);
                    _ticker.PlayerJoinGame(session);
                }

                if (!await _poiPersistence.DeliverBody(claim, Ready, Deliver) || !delivered)
                    return;
            }
            finished = await _db.AdvanceClaimAsync(claim, ClaimStep.Complete);
        }
        catch (Exception e)
        {
            Log.Error($"Stored character spawn failed: {e.GetType().Name}.");
        }
        finally
        {
            if (alternate != null && _alternates.GetValueOrDefault(user) == alternate)
                _alternates.Remove(user);
            if (!delivered && body.IsValid() && !TerminatingOrDeleted(body) && _mind.GetMind(body) == null)
                QueueDel(body);
            try
            {
                if (claimed && !handed && !delivered && alternate?.Spawned != true)
                    await _db.AdvanceClaimAsync(claim, ClaimStep.Release);
                var latest = finished ? null : await _db.GetStoredCharacterAsync(user, key);
                _revision++;
                if (_stored.TryGetValue(user, out var entries))
                {
                    if (latest == null)
                        entries.Remove(key);
                    else
                        entries[key] = latest;
                }
            }
            catch (Exception e)
            {
                Log.Error($"Stored character reconciliation failed: {e.GetType().Name}.");
            }
            _pending.Remove(key);
            if (!delivered)
                Notify(session, "strategic-return-failed");
        }
    }
}
