using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Prometheus;

namespace Content.Server.Database;

public sealed record SafetyBoxAdminItem(int Id, string? Data);

public sealed record SafetyBoxAdminDetails(SafetyDepositBoxSummary Box, int LatestItem, List<SafetyBoxAdminItem> Items)
{
    public const int ItemPageSize = 12;
}

public partial interface IServerDbManager
{
    Task<SafetyBoxAdminDetails?> GetSafetyBoxAdminDetails(Guid owner, Guid box, int afterItem, CancellationToken cancel);
    Task<bool> EditSafetyBoxAsync(SafetyBoxAdminDetails expected, int? removeItem, Guid? replacementBox, CancellationToken cancel);
}

public sealed partial class ServerDbManager
{
    public Task<SafetyBoxAdminDetails?> GetSafetyBoxAdminDetails(Guid owner, Guid box, int afterItem, CancellationToken cancel)
    {
        DbReadOpsMetric.Inc();
        return RunDbCommand(() => _db.GetSafetyBoxAdminDetails(owner, box, afterItem, cancel));
    }

    public Task<bool> EditSafetyBoxAsync(SafetyBoxAdminDetails expected, int? removeItem, Guid? replacementBox, CancellationToken cancel)
    {
        DbWriteOpsMetric.Inc();
        return RunDbCommand(() => _db.EditSafetyBoxAsync(expected, removeItem, replacementBox, cancel));
    }
}

public abstract partial class ServerDbBase
{
    public async Task<SafetyBoxAdminDetails?> GetSafetyBoxAdminDetails(Guid owner, Guid box, int afterItem, CancellationToken cancel)
    {
        await using var db = await GetDb(cancel);
        var context = db.DbContext;
        var matches = context.WayfarerSafetyDepositBox.AsNoTracking().Where(b => b.BoxId == box && b.OwnerUserId == owner &&
            (b.LastWithdrawn == null || b.LastWithdrawnRoundId != null || b.LastWithdrawn != b.PurchaseDate));
        var summary = await matches.Select(SafetyDepositBoxSummary.Projection).FirstOrDefaultAsync(cancel);
        if (summary == null)
            return null;

        var items = context.WayfarerSafetyDepositBoxItem.AsNoTracking().Where(i => i.BoxId == summary.Id);
        var latestItem = await items.MaxAsync(i => (int?) i.Id, cancel) ?? 0;
        var page = await items.Where(i => i.Id > afterItem).OrderBy(i => i.Id).Take(SafetyBoxAdminDetails.ItemPageSize + 1)
            .Select(i => new SafetyBoxAdminItem(i.Id, i.EntityData.Length <= 65536 ? i.EntityData : null))
            .ToListAsync(cancel);
        return new SafetyBoxAdminDetails(summary, latestItem, page);
    }

    public async Task<bool> EditSafetyBoxAsync(SafetyBoxAdminDetails expected, int? removeItem, Guid? replacementBox, CancellationToken cancel)
    {
        if (removeItem.HasValue == replacementBox.HasValue || removeItem.HasValue && expected.Box.LastWithdrawn.HasValue ||
            replacementBox == Guid.Empty || replacementBox == expected.Box.BoxId)
            return false;

        await using var db = await GetDb(cancel);
        var context = db.DbContext;
        await using var transaction = await context.Database.BeginTransactionAsync(cancel);
        var box = expected.Box;
        var matches = context.WayfarerSafetyDepositBox.Where(b => b.Id == box.Id && b.BoxId == box.BoxId &&
            b.OwnerUserId == box.OwnerUserId && b.CharacterIndex == box.CharacterIndex &&
            b.LastWithdrawn == box.LastWithdrawn && b.LastWithdrawnRoundId == box.LastWithdrawnRoundId &&
            (b.LastWithdrawn == null || b.LastWithdrawnRoundId != null || b.LastWithdrawn != b.PurchaseDate) &&
            b.Items.Count == box.ItemCount && (b.Items.Max(i => (int?) i.Id) ?? 0) == expected.LatestItem);

        var updated = replacementBox is { } replacement
            ? await matches.ExecuteUpdateAsync(setters => setters
                .SetProperty(b => b.BoxId, replacement)
                .SetProperty(b => b.LastWithdrawn, (DateTime?) null)
                .SetProperty(b => b.LastWithdrawnRoundId, (int?) null), cancel)
            : await matches.ExecuteUpdateAsync(setters => setters.SetProperty(b => b.BoxId, b => b.BoxId), cancel);
        if (updated != 1)
            return false;

        var items = context.WayfarerSafetyDepositBoxItem.Where(i => i.BoxId == box.Id);
        var removed = removeItem is { } id
            ? await items.Where(i => i.Id == id).ExecuteDeleteAsync(cancel)
            : await items.ExecuteDeleteAsync(cancel);
        if (removed != (removeItem.HasValue ? 1 : box.ItemCount))
            return false;

        cancel.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancel);
        return true;
    }
}
