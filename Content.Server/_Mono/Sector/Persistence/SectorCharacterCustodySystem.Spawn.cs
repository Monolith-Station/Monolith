using System.Threading.Tasks;
using Content.Server.Administration.Managers;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server.Station.Systems;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.CCVar;
using Content.Shared.Humanoid;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Content.Shared.Preferences;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Player;
using DeliveryResult = Content.Server._Mono.Sector.Persistence.SectorPoiPersistenceSystem.DeliveryResult;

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
        HasCustodyIdentity(session) && Connected(session) && round == _ticker.RoundId &&
        _ticker.RunLevel == GameRunLevel.InRound && !_ticker.DisallowLateJoin &&
        _poiPersistence.CanAccessStorage(stored.PersistenceKey, stored.ServerId) &&
        _stored.TryGetValue(session.UserId, out var entries) && entries.GetValueOrDefault(stored.CharacterKey) == stored &&
        _prefs.TryGetCachedPreferences(session.UserId, out var prefs) &&
        prefs.SelectedCharacter is HumanoidCharacterProfile profile && profile.CharacterKey == stored.CharacterKey;

    private void Status(CustodyStatusRequest message, EntitySessionEventArgs args)
    {
        var session = args.SenderSession;
        if (!Connected(session) || !_prefs.HavePreferencesLoaded(session))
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
        if (InLobby(session) && _mind.GetMind(user) == null && !_pending.ContainsKey(key) &&
            _stored.TryGetValue(user, out var entries) && entries.TryGetValue(key, out var stored) &&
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
        if (!InLobby(session) || _mind.GetMind(session.UserId) != null || !Current(session, offer.Stored, offer.Round) ||
            message.Job == null && offer.Berth == null || message.Job is { Length: 0 or > 128 } ||
            !TryBegin(offer.Stored.CharacterKey, session.UserId, offer.Stored.ServerId, offer.Stored.PersistenceKey,
                offer.Stored.CompanyId, offer.Stored.Kind, default, out var token))
            return;
        _ = Redeem(offer, message, token);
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

    internal bool Valid(Alternate alternate) => InLobby(alternate.Session) &&
        Current(alternate.Session, alternate.Claim.Character, alternate.Claim.Round) &&
        _ticker.CanWake(alternate.Session, alternate.Job, equipping: true);

    private bool Available(SectorPoiPersistenceSystem.ReturnBerth target) =>
        (!TryComp<Content.Shared.Buckle.Components.StrapComponent>(target.Berth, out var seat) || seat.BuckledEntities.Count == 0) &&
        (!TryComp<Content.Server._NF.CryoSleep.CryoSleepComponent>(target.Berth, out var pod) || pod.BodyContainer.ContainedEntity == null);

    private async Task<bool> AdvanceClaim(CharacterClaim claim, ClaimStep step)
    {
        try
        {
            return await _db.AdvanceClaimAsync(claim, step);
        }
        catch (Exception e)
        {
            Log.Error($"Stored character claim step {step} failed: {e.GetType().Name}.");
            return false;
        }
    }

    private Task SettleClaim(CharacterClaim claim, bool delivered, bool alternate, ClaimStep? rollback, Guid token)
    {
        return _poiPersistence.FenceCustody(async () =>
        {
            var stored = claim.Character;
            var user = claim.Account;
            var key = stored.CharacterKey;
            if (delivered)
            {
                if (alternate)
                    await AdvanceClaim(claim, ClaimStep.Handoff);
                if (await AdvanceClaim(claim, ClaimStep.Complete))
                {
                    Forget(user, key, token);
                    return;
                }
            }
            else if (rollback is { } step)
            {
                if (!await AdvanceClaim(claim, step) && step == ClaimStep.AbortBeforeDelivery)
                    await AdvanceClaim(claim, ClaimStep.Release);
            }

            var (ok, row) = await ReadStored(user, key);
            if (!ok)
                Remember(user, key, Placeholder(key, stored.ServerId, stored.PersistenceKey, stored.BerthKey,
                    stored.CompanyId, stored.Kind), token);
            else if (row == null)
                Forget(user, key, token);
            else
                Remember(user, key, row, token);
        });
    }

    private bool HasOccupant(EntityUid body) => HasComp<ActorComponent>(body) ||
        TryComp<MindContainerComponent>(body, out var container) && container.HasMind;

    internal DeliveryResult ResolveAttachment(ICommonSession session, CharacterSnapshotSystem.StagedCharacter staged, EntityUid createdMind)
    {
        var body = staged.Body;
        if (createdMind.IsValid())
        {
            if (!TryComp<MindComponent>(createdMind, out var mind) ||
                mind.UserId is { } owner && (owner != session.UserId || _mind.GetMind(owner) != createdMind))
                return DeliveryResult.Uncertain;
            if (mind.UserId == session.UserId && mind.OwnedEntity == body &&
                TryComp<MindContainerComponent>(body, out var container) && container.Mind == createdMind &&
                (!Connected(session) || session.AttachedEntity == body))
                return DeliveryResult.Delivered;
            if (mind.CurrentEntity != null || mind.OriginalOwnedEntity != null ||
                _players.TryGetSessionById(session.UserId, out var current) &&
                (current != session || current.AttachedEntity is { } attached && attached != body))
                return DeliveryResult.Uncertain;
            _mind.WipeMind(createdMind, mind);
            if (mind.UserId != null || _mind.GetMind(session.UserId) == createdMind)
                return DeliveryResult.Uncertain;
            Del(createdMind);
        }
        foreach (var member in staged.Members)
        {
            if (session.AttachedEntity == member || HasOccupant(member))
                return DeliveryResult.Uncertain;
        }

        _snapshots.Discard(staged);
        foreach (var member in staged.Members)
        {
            if (!Deleted(member))
                return DeliveryResult.Uncertain;
        }
        return DeliveryResult.Discarded;
    }

    private async Task Redeem(Offer offer, CustodyChoice choice, Guid token)
    {
        var (session, stored, round, _, berth) = offer;
        var user = session.UserId;
        var key = stored.CharacterKey;
        var claim = new CharacterClaim(user, stored, Guid.NewGuid(), round);
        var claimTouched = false;
        var delivered = false;
        ClaimStep? rollback = ClaimStep.Release;
        EntityUid body = default;
        CharacterSnapshotSystem.StagedCharacter? staged = null;
        Alternate? alternate = null;
        try
        {
            bool CanRedeem() => !Invalidated(token) && InLobby(session) && _mind.GetMind(user) == null &&
                Current(session, stored, round);
            await _prefs.WaitForProfileWrites(user, default);
            if (!CanRedeem())
                return;
            claimTouched = true;
            var payload = await _db.ClaimCharacterAsync(claim);
            if (payload == null || !CanRedeem())
            {
                Log.Warning($"Custody redeem aborted before staging for {user}: payload={(payload != null)}, canRedeem={CanRedeem()}.");
                return;
            }

            var originalJob = string.Empty;
            if (choice.Job is { } job)
            {
                if (!TryGetEntity(choice.Station, out var stationMaybe) || stationMaybe is not { } station ||
                    TerminatingOrDeleted(station) || EntityManager.IsQueuedForDeletion(station) ||
                    !HasComp<Content.Server.Station.Components.StationJobsComponent>(station) ||
                    !_jobs.TryGetJobSlot(station, job, out var slots) || slots is <= 0 || !_ticker.CanWake(session, job))
                    return;
                if (_alternates.TryGetValue(user, out var previous))
                {
                    if (previous.Session == session && Valid(previous))
                        return;
                    _alternates.Remove(user);
                }
                alternate = new Alternate(session, claim, station, job);
                _alternates[user] = alternate;
                _ticker.MakeJoinGame(session, station, job);
                if (alternate.Equipment != null)
                    await alternate.Equipment;
                if (!alternate.Spawned)
                    return;
                delivered = true;
                if (Connected(session) && _admins.IsAdmin(session) && _config.GetCVar(CCVars.AdminDeadminOnJoin))
                {
                    try
                    {
                        _admins.DeAdmin(session);
                    }
                    catch (Exception e)
                    {
                        Log.Error($"Stored character deadmin failed: {e.GetType().Name}.");
                    }
                }
            }
            else
            {
                if (berth == null || !_poiPersistence.IsCurrentBerth(stored, berth) || !Available(berth) ||
                    _mind.GetMind(user) != null || !_snapshots.TryStage(payload, out staged))
                {
                    Log.Warning($"Custody redeem failed pre-delivery for {user}: berth={(berth != null)}, current={(berth != null && _poiPersistence.IsCurrentBerth(stored, berth))}, available={(berth != null && Available(berth))}, hasMind={(_mind.GetMind(user) != null)}, staged={(body.IsValid())}.");
                    return;
                }
                body = staged.Body;
                originalJob = staged.Job;
                _snapshots.SetPaused(staged.Members, true);
                HumanoidCharacterProfile profile = default!;
                bool Ready()
                {
                    if (Invalidated(token) || !InLobby(session) || !Current(session, stored, round))
                        return false;
                    profile = _ticker.GetPlayerProfile(session);
                    var sleepCompany = SleepCompany(profile.Company, originalJob);
                    var hasBodyCompany = TryComp<CompanyComponent>(body, out var company);
                    var canWake = _ticker.CanWake(session, originalJob);
                    var ok = _poiPersistence.IsCurrentBerth(stored, berth) && Available(berth) &&
                        !TerminatingOrDeleted(body) && !EntityManager.IsQueuedForDeletion(body) &&
                        _mind.GetMind(user) == null && sleepCompany == stored.CompanyId &&
                        (!hasBodyCompany || company!.CompanyName.Id == stored.CompanyId) &&
                        canWake;
                    if (!ok)
                    {
                        Log.Warning($"Custody Ready() failed for {user}: currentBerth={_poiPersistence.IsCurrentBerth(stored, berth)}, available={Available(berth)}, sleepCompany={sleepCompany} vs {stored.CompanyId}, bodyCompany={(hasBodyCompany ? company!.CompanyName.Id : "none")}, canWake={canWake}, job={originalJob}.");
                    }
                    return ok;
                }

                EntityUid Attach()
                {
                    EntityUid createdMind = default;
                    try
                    {
                        var mind = _mind.CreateMind(null, profile.Name);
                        createdMind = mind.Owner;
                        _mind.SetUserId(mind, user);
                        _transform.SetCoordinates(body, Transform(berth.Berth).Coordinates);
                        _snapshots.Activate(staged);
                        if (TryComp<HumanoidAppearanceComponent>(body, out var humanoid))
                            Dirty(body, humanoid);
                        _blocker.UpdateCanMove(body);
                        foreach (var store in staged.OwnedStores)
                            store.AccountOwner = mind.Owner;
                        if (Connected(session) && session.AttachedEntity == null && _mind.GetMind(user) == mind.Owner &&
                            !TerminatingOrDeleted(body) && !EntityManager.IsQueuedForDeletion(body) && !HasOccupant(body))
                            _mind.TransferTo(mind, body);
                    }
                    catch (Exception e)
                    {
                        Log.Error($"Stored character attachment failed: {e.GetType().Name}.");
                    }
                    return createdMind;
                }

                DeliveryResult ResolveDelivery(bool ready)
                {
                    rollback = null;
                    var createdMind = ready ? Attach() : EntityUid.Invalid;
                    var result = ResolveAttachment(session, staged, createdMind);
                    if (result == DeliveryResult.Discarded)
                        rollback = ClaimStep.AbortBeforeDelivery;
                    if (result != DeliveryResult.Delivered)
                        return result;
                    delivered = true;
                    try
                    {
                        Bind(body, user, profile, originalJob);
                        _roles.MindAddJobRole(createdMind, silent: true, jobPrototype: originalJob);
                    }
                    catch (Exception e)
                    {
                        Log.Error($"Stored character role failed: {e.GetType().Name}.");
                    }
                    if (Connected(session) && _admins.IsAdmin(session) && _config.GetCVar(CCVars.AdminDeadminOnJoin))
                    {
                        try
                        {
                            _admins.DeAdmin(session);
                        }
                        catch (Exception e)
                        {
                            Log.Error($"Stored character deadmin failed: {e.GetType().Name}.");
                        }
                    }
                    if (Connected(session))
                    {
                        try
                        {
                            _ticker.FinishCustodyWake(session);
                        }
                        catch (Exception e)
                        {
                            Log.Error($"Stored character join failed: {e.GetType().Name}.");
                        }
                    }
                    return DeliveryResult.Delivered;
                }

                if (await _poiPersistence.DeliverBody(claim, Ready, ResolveDelivery) == DeliveryResult.Discarded)
                    rollback = null;
            }
        }
        catch (Exception e)
        {
            Log.Error($"Stored character spawn failed: {e.GetType().Name}.");
        }
        finally
        {
            try
            {
                if (alternate != null && _alternates.GetValueOrDefault(user) == alternate)
                    _alternates.Remove(user);
                if (alternate?.Spawned == true)
                    delivered = true;
                if (rollback == ClaimStep.Release && staged != null)
                {
                    rollback = null;
                    if (ResolveAttachment(session, staged, default) == DeliveryResult.Discarded)
                        rollback = ClaimStep.Release;
                }
            }
            catch (Exception e)
            {
                Log.Error($"Stored character cleanup failed: {e.GetType().Name}.");
            }
            try
            {
                if (claimTouched)
                    await SettleClaim(claim, delivered, alternate != null, rollback, token);
            }
            catch (Exception e)
            {
                Log.Error($"Stored character reconciliation failed: {e.GetType().Name}.");
                if (claimTouched)
                {
                    try
                    {
                        Remember(user, key, Placeholder(key, stored.ServerId, stored.PersistenceKey,
                            stored.BerthKey, stored.CompanyId, stored.Kind), token);
                    }
                    catch (Exception inner)
                    {
                        Log.Error($"Stored character fallback failed: {inner.GetType().Name}.");
                    }
                }
            }
            finally
            {
                var invalidated = Invalidated(token);
                Release(key, token);
                if (!delivered && !invalidated)
                {
                    try
                    {
                        Notify(session, "strategic-return-failed");
                    }
                    catch (Exception e)
                    {
                        Log.Error($"Stored character notification failed: {e.GetType().Name}.");
                    }
                }
            }
        }
    }
}
