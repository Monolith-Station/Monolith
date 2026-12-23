using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Shared.GameTicking;
using Content.Shared.Preferences;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorCharacterCustodySystem
{
    private sealed record ActiveCharacter(NetUserId Account, Guid Key, string Company, string Job);
    private Dictionary<EntityUid, ActiveCharacter> _active = new();
    private Dictionary<NetUserId, Dictionary<Guid, StoredCharacter>> _stored = new();
    private HashSet<Guid> _pending = new();
    private int _revision;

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
            _stored[user] = entries.ToDictionary(c => c.CharacterKey);
            return;
        }
    }

    internal void Disconnect(ICommonSession session)
    {
        _stored.Remove(session.UserId);
        _offers.Remove(session.UserId);
    }

    private bool Connected(ICommonSession session) =>
        _players.TryGetSessionById(session.UserId, out var current) && current == session;

    internal bool Locked(NetUserId user, Guid key) => key != Guid.Empty &&
        (_pending.Contains(key) || _stored.TryGetValue(user, out var entries) && entries.ContainsKey(key));

    internal void Invalidate(string server, string? site, string? company = null)
    {
        _revision++;
        foreach (var (user, entries) in _stored)
        {
            foreach (var (key, stored) in entries.ToArray())
            {
                if (stored.ServerId != server || site != null && site != stored.PersistenceKey ||
                    company != null && (stored.Kind != "bed" || stored.CompanyId != company || stored.State == "handoff"))
                    continue;
                entries.Remove(key);
                _offers.Remove(user);
            }
        }
    }

    private void Bind(EntityUid body, NetUserId user, HumanoidCharacterProfile profile, string? job)
    {
        if (profile.CharacterKey != Guid.Empty && !string.IsNullOrEmpty(job))
            _active[body] = new ActiveCharacter(user, profile.CharacterKey, profile.Company, job);
    }

    private void Spawned(PlayerSpawnCompleteEvent ev) => Bind(ev.Mob, ev.Player.UserId, ev.Profile, ev.JobId);

    private void Cleanup(RoundRestartCleanupEvent ev)
    {
        _active.Clear();
        _offers.Clear();
        _revision++;
    }
}
