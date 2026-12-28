using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Robust.Shared.Network;

namespace Content.Server.Database;

public sealed record StoredCharacter(Guid CharacterKey, string ServerId, string PersistenceKey, Guid BerthKey,
    string CompanyId, string Kind, string State, long Revision, int PayloadVersion);

public sealed record CharacterClaim(NetUserId Account, StoredCharacter Character, Guid Token, int Round);

public enum ClaimStep : byte
{
    Release,
    AbortBeforeDelivery,
    Handoff,
    Complete,
}

public partial interface IServerDbManager
{
    Task<List<StoredCharacter>> GetStoredCharactersAsync(NetUserId account);
    Task<StoredCharacter?> GetStoredCharacterAsync(NetUserId account, Guid key);
    Task<bool> IsBerthOccupiedAsync(string server, string site, Guid berth);
    Task<bool> StoreCharacterAsync(NetUserId account, string profileCompany, SectorPersistentPoi site, SectorCharacterCustody body);
    Task<string?> ClaimCharacterAsync(CharacterClaim claim);
    Task<bool> AdvanceClaimAsync(CharacterClaim claim, ClaimStep step);
    Task<int> RemoveBedOccupantsAsync(string server, string site, string company);
}

public sealed partial class ServerDbManager
{
    public Task<List<StoredCharacter>> GetStoredCharactersAsync(NetUserId account)
    {
        DbReadOpsMetric.Inc();
        return RunDbCommand(() => _db.GetStoredCharactersAsync(account));
    }

    public Task<StoredCharacter?> GetStoredCharacterAsync(NetUserId account, Guid key)
    {
        DbReadOpsMetric.Inc();
        return RunDbCommand(() => _db.GetStoredCharacterAsync(account, key));
    }

    public Task<bool> IsBerthOccupiedAsync(string server, string site, Guid berth)
    {
        DbReadOpsMetric.Inc();
        return RunDbCommand(() => _db.IsBerthOccupiedAsync(server, site, berth));
    }

    public Task<bool> StoreCharacterAsync(NetUserId account, string profileCompany, SectorPersistentPoi site, SectorCharacterCustody body)
    {
        DbWriteOpsMetric.Inc();
        return RunDbCommand(() => _db.StoreCharacterAsync(account, profileCompany, site, body));
    }

    public Task<string?> ClaimCharacterAsync(CharacterClaim claim)
    {
        DbWriteOpsMetric.Inc();
        return RunDbCommand(() => _db.ClaimCharacterAsync(claim));
    }

    public Task<bool> AdvanceClaimAsync(CharacterClaim claim, ClaimStep step)
    {
        DbWriteOpsMetric.Inc();
        return RunDbCommand(() => _db.AdvanceClaimAsync(claim, step));
    }

    public Task<int> RemoveBedOccupantsAsync(string server, string site, string company)
    {
        DbWriteOpsMetric.Inc();
        return RunDbCommand(() => _db.RemoveBedOccupantsAsync(server, site, company));
    }
}

public abstract partial class ServerDbBase
{
    private static IQueryable<SectorCharacterCustody> OwnedCustody(ServerDbContext context, NetUserId account, Guid key)
    {
        var user = account.UserId;
        return context.SectorCharacterCustody.Where(c => c.CharacterKey == key &&
            context.Profile.Any(p => p.CharacterKey == c.CharacterKey && p.Preference.UserId == user));
    }

    internal async Task<List<StoredCharacter>> GetStoredCharactersAsync(NetUserId account)
    {
        await using var db = await GetDb();
        var context = db.DbContext;
        var user = account.UserId;
        return await context.SectorCharacterCustody
            .Where(c => context.Profile.Any(p => p.CharacterKey == c.CharacterKey && p.Preference.UserId == user))
            .Select(c => new StoredCharacter(c.CharacterKey, c.ServerId, c.PersistenceKey, c.BerthKey,
                c.CompanyId, c.Kind, c.State, c.Revision, c.PayloadVersion))
            .ToListAsync();
    }

    internal async Task<StoredCharacter?> GetStoredCharacterAsync(NetUserId account, Guid key)
    {
        await using var db = await GetDb();
        return await OwnedCustody(db.DbContext, account, key)
            .Select(c => new StoredCharacter(c.CharacterKey, c.ServerId, c.PersistenceKey, c.BerthKey,
                c.CompanyId, c.Kind, c.State, c.Revision, c.PayloadVersion))
            .SingleOrDefaultAsync();
    }

    internal async Task<bool> IsBerthOccupiedAsync(string server, string site, Guid berth)
    {
        await using var db = await GetDb();
        return await db.DbContext.SectorCharacterCustody.AnyAsync(c =>
            c.ServerId == server && c.PersistenceKey == site && c.BerthKey == berth);
    }

    internal async Task<bool> StoreCharacterAsync(NetUserId account, string profileCompany, SectorPersistentPoi site, SectorCharacterCustody body)
    {
        if (body.ServerId != site.ServerId || body.PersistenceKey != site.PersistenceKey ||
            body.CompanyId != site.OwnerCompany || body.CompanyId == "None" || body.Kind is not ("bed" or "pod") ||
            body.CharacterKey == Guid.Empty || body.BerthKey == Guid.Empty || body.PayloadVersion != 1 ||
            string.IsNullOrWhiteSpace(body.BodyPayload) || string.IsNullOrWhiteSpace(site.Payload))
            return false;

        await using var db = await GetDb();
        var context = db.DbContext;
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var user = account.UserId;
        if (!await context.Profile.AnyAsync(p => p.CharacterKey == body.CharacterKey && p.Preference.UserId == user &&
                p.Company == profileCompany && !p.Items.Any(i => !i.Sticky)) ||
            await context.SectorCharacterCustody.AnyAsync(c => c.CharacterKey == body.CharacterKey ||
                c.ServerId == body.ServerId && c.PersistenceKey == body.PersistenceKey && c.BerthKey == body.BerthKey))
            return false;

        body.State = "stored";
        body.ClaimToken = null;
        body.ClaimRound = null;
        body.UpdatedAt = DateTime.UtcNow;
        body.Revision = body.UpdatedAt.Ticks;
        await UpsertSectorPersistentPoiAsync(context, site, CancellationToken.None);
        context.SectorCharacterCustody.Add(body);
        await context.SaveChangesAsync();
        await transaction.CommitAsync();
        return true;
    }

    private static IQueryable<SectorCharacterCustody> MatchClaim(ServerDbContext context, CharacterClaim claim)
    {
        var stored = claim.Character;
        return OwnedCustody(context, claim.Account, stored.CharacterKey)
            .Where(c => c.ServerId == stored.ServerId && c.PersistenceKey == stored.PersistenceKey &&
                c.BerthKey == stored.BerthKey && c.CompanyId == stored.CompanyId && c.Kind == stored.Kind &&
                c.PayloadVersion == stored.PayloadVersion);
    }

    internal async Task<string?> ClaimCharacterAsync(CharacterClaim claim)
    {
        if (claim.Token == Guid.Empty || claim.Character.State != "stored" || claim.Character.PayloadVersion != 1)
            return null;

        await using var db = await GetDb();
        var context = db.DbContext;
        await using var transaction = await context.Database.BeginTransactionAsync();
        var match = MatchClaim(context, claim);
        var now = DateTime.UtcNow;
        var updated = await match.Where(c => c.State == "stored" && c.Revision == claim.Character.Revision &&
                c.ClaimToken == null && c.ClaimRound == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.State, "claimed")
                .SetProperty(c => c.Revision, c => c.Revision + 1)
                .SetProperty(c => c.ClaimToken, claim.Token)
                .SetProperty(c => c.ClaimRound, claim.Round)
                .SetProperty(c => c.UpdatedAt, now));
        if (updated != 1)
            return null;

        var payload = await match.Select(c => c.BodyPayload).SingleAsync();
        await transaction.CommitAsync();
        return payload;
    }

    internal async Task<bool> AdvanceClaimAsync(CharacterClaim claim, ClaimStep step)
    {
        await using var db = await GetDb();
        var pending = MatchClaim(db.DbContext, claim)
            .Where(c => c.ClaimToken == claim.Token && c.ClaimRound == claim.Round);
        if (step == ClaimStep.Complete)
            return await pending.Where(c => c.State == "handoff" && c.Revision == claim.Character.Revision + 2)
                .ExecuteDeleteAsync() == 1;

        if (step is not (ClaimStep.Release or ClaimStep.Handoff or ClaimStep.AbortBeforeDelivery))
            return false;

        var abort = step == ClaimStep.AbortBeforeDelivery;
        var state = abort ? "handoff" : "claimed";
        var revision = claim.Character.Revision + (abort ? 2 : 1);
        var release = step != ClaimStep.Handoff;
        var now = DateTime.UtcNow;
        return await pending.Where(c => c.State == state && c.Revision == revision)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.State, release ? "stored" : "handoff")
                .SetProperty(c => c.Revision, c => c.Revision + 1)
                .SetProperty(c => c.ClaimToken, release ? (Guid?) null : claim.Token)
                .SetProperty(c => c.ClaimRound, release ? (int?) null : claim.Round)
                .SetProperty(c => c.UpdatedAt, now)) == 1;
    }

    internal async Task<int> RemoveBedOccupantsAsync(string server, string site, string company)
    {
        await using var db = await GetDb();
        return await db.DbContext.SectorCharacterCustody
            .Where(c => c.ServerId == server && c.PersistenceKey == site && c.CompanyId == company &&
                c.Kind == "bed" && (c.State == "stored" || c.State == "claimed"))
            .ExecuteDeleteAsync();
    }
}
