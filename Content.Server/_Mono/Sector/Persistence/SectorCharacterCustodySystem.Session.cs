using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Shared.GameTicking;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Robust.Shared.Enums;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorCharacterCustodySystem
{
    private enum InvalidationKind : byte
    {
        None,
        Cleanup,
        Removed,
    }

    [Dependency] private IPrototypeManager _custodyPrototypes = default!;

    private sealed record ActiveCharacter(NetUserId Account, Guid Key, string ProfileCompany, string Company, string Job);
    private sealed class PendingScope
    {
        public readonly Guid Token;
        public readonly NetUserId Account;
        public readonly Guid CharacterKey;
        public readonly string ServerId;
        public readonly string? PersistenceKey;
        public readonly string? CompanyId;
        public readonly string? Kind;
        public EntityUid Body;
        public bool Retained;

        public PendingScope(Guid token, NetUserId account, Guid characterKey, string serverId, string? persistenceKey,
            string? companyId, string? kind, EntityUid body)
        {
            Token = token;
            Account = account;
            CharacterKey = characterKey;
            ServerId = serverId;
            PersistenceKey = persistenceKey;
            CompanyId = companyId;
            Kind = kind;
            Body = body;
        }
    }
    private Dictionary<EntityUid, ActiveCharacter> _active = new();
    private Dictionary<NetUserId, Dictionary<Guid, StoredCharacter>> _stored = new();
    private Dictionary<Guid, Guid> _pending = new();
    private Dictionary<Guid, PendingScope> _pendingScopes = new();
    private Dictionary<EntityUid, PendingScope> _reservedScopes = new();
    private Dictionary<Guid, InvalidationKind> _invalidated = new();
    private int _revision;

    private bool TryBegin(Guid key, NetUserId account, string server, string? site, string? company, string? kind,
        EntityUid body, out Guid token)
    {
        token = Guid.Empty;
        if (key == Guid.Empty || _pending.ContainsKey(key))
            return false;
        token = Guid.NewGuid();
        _pending.Add(key, token);
        _pendingScopes.Add(token, new PendingScope(token, account, key, server, site, company, kind, body));
        return true;
    }

    private void Release(Guid key, Guid token)
    {
        if (_pending.TryGetValue(key, out var current) && current == token)
            _pending.Remove(key);
        if (_pendingScopes.Remove(token, out var scope) && scope.Body != default &&
            _reservedScopes.TryGetValue(scope.Body, out var reserved) && reserved == scope)
            UnreserveBody(scope.Body);
        _invalidated.Remove(token);
    }

    private InvalidationKind InvalidationFor(Guid token) =>
        _invalidated.GetValueOrDefault(token, InvalidationKind.None);

    private bool Invalidated(Guid token) => InvalidationFor(token) != InvalidationKind.None;

    private void MarkInvalidated(Guid token, InvalidationKind kind)
    {
        if (kind == InvalidationKind.None)
            return;
        if (kind == InvalidationKind.Cleanup &&
            _invalidated.GetValueOrDefault(token, InvalidationKind.None) == InvalidationKind.Removed)
            return;
        _invalidated[token] = kind;
    }

    private void Retain(Guid token)
    {
        if (_pendingScopes.TryGetValue(token, out var scope))
            scope.Retained = true;
    }

    private void ReserveBody(EntityUid body, Guid token)
    {
        _reserved.Add(body);
        if (_pendingScopes.TryGetValue(token, out var scope))
        {
            scope.Body = body;
            _reservedScopes[body] = scope;
        }
    }

    private void UnreserveBody(EntityUid body)
    {
        _reserved.Remove(body);
        _reservedScopes.Remove(body);
    }

    private bool Remember(NetUserId user, Guid key, StoredCharacter stored, Guid token)
    {
        if (!_pending.TryGetValue(key, out var current) || current != token)
            return false;
        if (!_stored.TryGetValue(user, out var entries))
            _stored[user] = entries = new();
        if (entries.TryGetValue(key, out var existing))
        {
            if (stored.State != "unknown" && existing.State != "unknown" && stored.Revision < existing.Revision)
                return false;
            if (existing == stored)
                return true;
        }
        entries[key] = stored;
        _revision++;
        return true;
    }

    private bool Forget(NetUserId user, Guid key, Guid token)
    {
        if (!_pending.TryGetValue(key, out var current) || current != token)
            return false;
        if (!_stored.TryGetValue(user, out var entries) || !entries.Remove(key))
            return false;
        _revision++;
        return true;
    }

    private async Task<(bool Ok, StoredCharacter? Row)> ReadStored(NetUserId user, Guid key)
    {
        try
        {
            return (true, await _db.GetStoredCharacterAsync(user, key));
        }
        catch (Exception e)
        {
            Log.Error($"Stored character confirmation failed: {e.GetType().Name}.");
            return (false, null);
        }
    }

    private StoredCharacter Placeholder(Guid key, string server, string? site, Guid berth, string company, string? kind) =>
        new(key, server, site ?? string.Empty, berth, company, kind ?? string.Empty, "unknown", -1, 1);

    internal async Task Load(ICommonSession session, CancellationToken cancel)
    {
        var user = session.UserId;
        while (true)
        {
            var revision = _revision;
            var entries = await _db.GetStoredCharactersAsync(user);
            cancel.ThrowIfCancellationRequested();
            if (!Connected(session))
                return;
            if (revision != _revision)
                continue;
            var fresh = entries.ToDictionary(c => c.CharacterKey);
            if (_stored.TryGetValue(user, out var existing))
            {
                foreach (var (key, stored) in existing)
                {
                    if (stored.State == "unknown" && !fresh.ContainsKey(key))
                        fresh[key] = stored;
                }
            }
            _stored[user] = fresh;
            foreach (var (body, scope) in _reservedScopes.ToArray())
            {
                if (scope.Account != user)
                    continue;
                if (_pendingScopes.ContainsKey(scope.Token))
                    continue;
                if (TerminatingOrDeleted(body) || EntityManager.IsQueuedForDeletion(body))
                {
                    UnreserveBody(body);
                    continue;
                }
                if (Transform(body).ParentUid.IsValid() || _mind.GetMind(body) != null)
                    continue;
                UnreserveBody(body);
                QueueDel(body);
            }
            return;
        }
    }

    internal void Disconnect(ICommonSession session)
    {
        var user = session.UserId;
        var replaced = _players.TryGetSessionById(user, out var current) && current != session;
        if (!replaced && _stored.Remove(user))
            _revision++;
        if (_offers.TryGetValue(user, out var offer) && offer.Session == session)
            _offers.Remove(user);
        if (_alternates.TryGetValue(user, out var alternate) && alternate.Session == session)
            _alternates.Remove(user);
    }

    private static bool HasCustodyIdentity(ICommonSession session) => session.Channel.AuthType == LoginType.LoggedIn;

    private bool Connected(ICommonSession session) => session.Status == SessionStatus.InGame &&
        _players.TryGetSessionById(session.UserId, out var current) && current == session;

    internal bool Locked(NetUserId user, Guid key) => key != Guid.Empty &&
        (_pending.ContainsKey(key) || _stored.TryGetValue(user, out var entries) && entries.ContainsKey(key));

    internal void Invalidate(string server, string? site, string? company = null)
    {
        _revision++;
        static bool Matches(string server, string? site, string? company, string candidateServer,
            string? candidateSite, string? candidateCompany, string? kind)
        {
            return candidateServer == server && (site == null || site == candidateSite) &&
                (company == null || kind == "bed" && candidateCompany == company);
        }

        foreach (var (token, scope) in _pendingScopes.ToArray())
        {
            if (!Matches(server, site, company, scope.ServerId, scope.PersistenceKey, scope.CompanyId, scope.Kind))
                continue;
            MarkInvalidated(token, InvalidationKind.Removed);
            if (!scope.Retained)
                continue;
            scope.Retained = false;
            if (_pending.TryGetValue(scope.CharacterKey, out var current) && current == token)
                _pending.Remove(scope.CharacterKey);
            _pendingScopes.Remove(token);
            _invalidated.Remove(token);
            var body = scope.Body;
            scope.Body = default;
            if (body != default)
            {
                _reserved.Remove(body);
                _reservedScopes.Remove(body);
                if (!TerminatingOrDeleted(body) && !EntityManager.IsQueuedForDeletion(body) &&
                    !Transform(body).ParentUid.IsValid() && _mind.GetMind(body) == null)
                    QueueDel(body);
            }
        }
        foreach (var (body, scope) in _reservedScopes.ToArray())
        {
            if (!Matches(server, site, company, scope.ServerId, scope.PersistenceKey, scope.CompanyId, scope.Kind) ||
                _pendingScopes.ContainsKey(scope.Token))
                continue;
            UnreserveBody(body);
            if (!TerminatingOrDeleted(body) && !EntityManager.IsQueuedForDeletion(body) &&
                !Transform(body).ParentUid.IsValid() && _mind.GetMind(body) == null)
                QueueDel(body);
        }
        foreach (var (user, entries) in _stored)
        {
            foreach (var (key, stored) in entries.ToArray())
            {
                if (!Matches(server, site, company, stored.ServerId, stored.PersistenceKey, stored.CompanyId, stored.Kind) ||
                    company != null && stored.State is "handoff" or "unknown")
                    continue;
                entries.Remove(key);
            }
        }
        foreach (var (user, offer) in _offers.ToArray())
        {
            if (offer.Stored.ServerId == server && (site == null || offer.Stored.PersistenceKey == site))
                _offers.Remove(user);
        }
        foreach (var (user, alternate) in _alternates.ToArray())
        {
            if (Matches(server, site, company, alternate.Claim.Character.ServerId,
                    alternate.Claim.Character.PersistenceKey, alternate.Claim.Character.CompanyId,
                    alternate.Claim.Character.Kind))
                _alternates.Remove(user);
        }
    }

    private string SleepCompany(string profileCompany, string job) =>
        _custodyPrototypes.TryIndex<JobPrototype>(job, out var prototype) && prototype.AssignedCompany.Id is { } assigned &&
        assigned != "None" ? assigned : profileCompany;

    private void Bind(EntityUid body, NetUserId user, HumanoidCharacterProfile profile, string? job)
    {
        if (profile.CharacterKey != Guid.Empty && !string.IsNullOrEmpty(job))
            _active[body] = new ActiveCharacter(user, profile.CharacterKey, profile.Company, SleepCompany(profile.Company, job), job);
    }

    private void Spawned(PlayerSpawnCompleteEvent ev) => Bind(ev.Mob, ev.Player.UserId, ev.Profile, ev.JobId);

    private void Cleanup(RoundRestartCleanupEvent ev)
    {
        foreach (var scope in _pendingScopes.Values)
        {
            MarkInvalidated(scope.Token, InvalidationKind.Cleanup);
            if (scope.Retained)
                scope.Body = default;
        }
        _active.Clear();
        _offers.Clear();
        _alternates.Clear();
        _reserved.Clear();
        _reservedScopes.Clear();
        _revision++;
    }
}
