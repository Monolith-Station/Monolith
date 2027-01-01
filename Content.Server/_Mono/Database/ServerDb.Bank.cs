using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Prometheus;

namespace Content.Server.Database;

public sealed record BankProfile(Guid UserId, int ProfileId, int Slot, string Name, int Balance, bool Selected, bool Ironman)
{
    public const int ListLimit = 32;
    public const string IronmanTrait = "Ironman";
}

public sealed record BankChange(Guid UserId, int Slot, int Before, int After, long SavingsBefore = 0, long SavingsAfter = 0);

public interface IBankSettlement : IAsyncDisposable
{
    void Commit();
}

public partial interface IServerDbManager
{
    Task<IBankSettlement?> PrepareBankSettlementAsync(BankChange first, BankChange? second, CancellationToken cancel);
    Task<(long Sender, long Recipient)?> TryTransferMonoCoinsAsync(Guid sender, Guid recipient, long amount, CancellationToken cancel = default);
    Task<List<Guid>> FindBankOwnersAsync(string username, CancellationToken cancel);
    Task<List<BankProfile>> GetBankProfilesAsync(Guid userId, int? slot, CancellationToken cancel);
    Task<bool> TryAdjustBankBalanceAsync(BankProfile profile, int delta, CancellationToken cancel);
}

public sealed partial class ServerDbManager
{
    public async Task<IBankSettlement?> PrepareBankSettlementAsync(BankChange first, BankChange? second, CancellationToken cancel)
    {
        DbWriteOpsMetric.Inc();
        using var _ = DbActiveOps.TrackInProgress();
        if (_synchronous)
            return await RunDbCommandCoreSync(() => _db.PrepareBankSettlementAsync(first, second, cancel));

        return await Task.Run(() => _db.PrepareBankSettlementAsync(first, second, cancel), cancel).ConfigureAwait(false);
    }

    public Task<(long Sender, long Recipient)?> TryTransferMonoCoinsAsync(Guid sender, Guid recipient, long amount, CancellationToken cancel = default)
    {
        DbWriteOpsMetric.Inc();
        return RunDbCommand(() => _db.TryTransferMonoCoinsAsync(sender, recipient, amount, cancel));
    }

    public Task<List<Guid>> FindBankOwnersAsync(string username, CancellationToken cancel)
    {
        DbReadOpsMetric.Inc();
        return RunDbCommand(() => _db.FindBankOwnersAsync(username, cancel));
    }

    public Task<List<BankProfile>> GetBankProfilesAsync(Guid userId, int? slot, CancellationToken cancel)
    {
        DbReadOpsMetric.Inc();
        return RunDbCommand(() => _db.GetBankProfilesAsync(userId, slot, cancel));
    }

    public Task<bool> TryAdjustBankBalanceAsync(BankProfile profile, int delta, CancellationToken cancel)
    {
        DbWriteOpsMetric.Inc();
        return RunDbCommand(() => _db.TryAdjustBankBalanceAsync(profile, delta, cancel));
    }
}

public abstract partial class ServerDbBase
{
    public async Task<List<Guid>> FindBankOwnersAsync(string username, CancellationToken cancel)
    {
        var normalized = username.Trim().ToUpperInvariant();
        await using var db = await GetDb(cancel);
        return await db.DbContext.Player
            .Where(p => p.LastSeenUserName.Trim().ToUpper() == normalized)
            .Select(p => p.UserId)
            .Take(2)
            .ToListAsync(cancel);
    }

    public async Task<List<BankProfile>> GetBankProfilesAsync(Guid userId, int? slot, CancellationToken cancel)
    {
        await using var db = await GetDb(cancel);
        return await db.DbContext.Profile
            .AsNoTracking()
            .Where(p => p.Preference.UserId == userId && (slot == null || p.Slot == slot))
            .OrderBy(p => p.Slot)
            .Take(slot == null ? BankProfile.ListLimit + 1 : 1)
            .Select(p => new BankProfile(p.Preference.UserId, p.Id, p.Slot, p.CharacterName.Substring(0, 64),
                p.BankBalance, p.Slot == p.Preference.SelectedCharacterSlot,
                p.Traits.Any(t => t.TraitName == BankProfile.IronmanTrait)))
            .ToListAsync(cancel);
    }

    public async Task<(long Sender, long Recipient)?> TryTransferMonoCoinsAsync(Guid sender, Guid recipient, long amount,
        CancellationToken cancel = default)
    {
        if (amount <= 0 || sender == recipient)
            return null;

        await using var db = await GetDb(cancel);
        var context = db.DbContext;
        await using var transaction = await context.Database.BeginTransactionAsync(cancel);
        var (first, second) = sender.CompareTo(recipient) < 0 ? (sender, recipient) : (recipient, sender);
        if (!await ApplyAsync(first) || !await ApplyAsync(second))
            return null;

        var balances = await context.Preference
            .Where(p => p.UserId == sender || p.UserId == recipient)
            .Select(p => new { p.UserId, p.MonoCoins })
            .ToDictionaryAsync(p => p.UserId, p => p.MonoCoins, cancel);
        var result = (balances[sender], balances[recipient]);
        cancel.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancel);
        return result;

        async Task<bool> ApplyAsync(Guid userId)
        {
            var delta = userId == sender ? -amount : amount;
            var minimum = userId == sender ? amount : 0L;
            var maximum = userId == sender ? long.MaxValue : long.MaxValue - amount;
            return await context.Preference
                .Where(p => p.UserId == userId && p.MonoCoins >= minimum && p.MonoCoins <= maximum)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.MonoCoins, p => p.MonoCoins + delta), cancel) == 1;
        }
    }

    private sealed class BankSettlement(DbGuard db, IDbContextTransaction transaction) : IBankSettlement
    {
        public void Commit() => transaction.Commit();

        public async ValueTask DisposeAsync()
        {
            try
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await db.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public async Task<IBankSettlement?> PrepareBankSettlementAsync(BankChange first, BankChange? second,
        CancellationToken cancel)
    {
        if (second != null)
        {
            if (first.UserId == second.UserId)
                return null;
            if (first.UserId.CompareTo(second.UserId) > 0)
                (first, second) = (second, first);
        }

        var db = await GetDb(cancel);
        var context = db.DbContext;
        BankSettlement? settlement = null;
        var prepared = false;
        try
        {
            settlement = new BankSettlement(db, await context.Database.BeginTransactionAsync(cancel));
            if (!await ApplyAsync(first) || second != null && !await ApplyAsync(second))
                return null;

            cancel.ThrowIfCancellationRequested();
            prepared = true;
            return settlement;
        }
        finally
        {
            if (settlement == null)
                await db.DisposeAsync();
            else if (!prepared)
                await settlement.DisposeAsync();
        }

        async Task<bool> ApplyAsync(BankChange change)
        {
            if (change.Before < 0 || change.After < 0 || change.SavingsBefore < 0 || change.SavingsAfter < 0)
                return false;

            var updated = await context.Profile
                .Where(p => p.Preference.UserId == change.UserId && p.Slot == change.Slot && p.BankBalance == change.Before)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.BankBalance, change.After), cancel);
            if (updated != 1)
                return false;

            return change.SavingsBefore == change.SavingsAfter || await context.Preference
                .Where(p => p.UserId == change.UserId && p.MonoCoins == change.SavingsBefore)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.MonoCoins, change.SavingsAfter), cancel) == 1;
        }
    }

    public async Task<bool> TryAdjustBankBalanceAsync(BankProfile profile, int delta, CancellationToken cancel)
    {
        if (delta == 0 || profile.Balance < 0 || (long) profile.Balance + delta is < 0 or > int.MaxValue)
            return false;

        await using var db = await GetDb(cancel);
        var context = db.DbContext;
        await using var transaction = await context.Database.BeginTransactionAsync(cancel);
        var updated = await context.Profile
            .Where(p => p.Preference.UserId == profile.UserId && p.Slot == profile.Slot && p.Id == profile.ProfileId &&
                        p.BankBalance == profile.Balance &&
                        (delta > 0 || !p.Traits.Any(t => t.TraitName == BankProfile.IronmanTrait)))
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.BankBalance, p => p.BankBalance + delta), cancel);
        if (updated != 1)
            return false;

        cancel.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancel);
        return true;
    }
}
