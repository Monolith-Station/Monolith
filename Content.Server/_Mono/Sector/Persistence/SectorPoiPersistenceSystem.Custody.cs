using System.Threading.Tasks;
using Content.Server._NF.CryoSleep;
using Content.Server.Database;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Persistence;
using Robust.Shared.Network;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorPoiPersistenceSystem
{
    private sealed record PendingStorage(NetUserId Account, EntityUid Berth, SectorCharacterCustody Body,
        uint OwnershipRevision, Func<bool> StillReserved);

    private bool CustodyAllowed(string key) => _inRound && !_wipedAll && !string.IsNullOrWhiteSpace(key) &&
        !_skipSave.Contains(key) && _ticker.CurrentPreset?.DisablePoiSaving != true;

    internal void Captured(EntityUid grid, string displacedCompany)
    {
        if (!TryComp<PersistentPoiComponent>(grid, out var poi) || !poi.PersistGrid || !poi.ReadyToSave ||
            !CustodyAllowed(poi.PersistenceKey))
            return;

        _saves = ClearBedsAsync(_saves, ServerId, poi.PersistenceKey, grid, displacedCompany);
    }

    private async Task ClearBedsAsync(Task previous, string server, string key, EntityUid grid, string company)
    {
        try
        {
            await previous;
            var count = await _db.RemoveBedOccupantsAsync(server, key, company);
            if (count != 0)
                Log.Info($"Control change at '{key}' removed {count} bed occupants.");
        }
        catch (Exception e)
        {
            if (!TerminatingOrDeleted(grid))
                _skipSave.Add(key);
            Log.Error($"Failed to clear bed occupants at '{key}': {e.GetType().Name}.");
        }
    }

    private bool CanCommitStorage(PendingStorage storage, EntityUid grid)
    {
        var body = storage.Body;
        return body.ServerId == ServerId && IsCurrentBerth(new ReturnBerth(grid, storage.Berth, storage.OwnershipRevision),
            body.PersistenceKey, body.CompanyId, body.BerthKey, body.Kind) && storage.StillReserved();
    }

    internal sealed record ReturnBerth(EntityUid Grid, EntityUid Berth, uint OwnershipRevision);

    internal ReturnBerth? FindReturnBerth(StoredCharacter stored)
    {
        if (!CustodyAllowed(stored.PersistenceKey) || stored.ServerId != ServerId || stored.State != "stored" ||
            stored.PayloadVersion != 1 || stored.BerthKey == Guid.Empty)
            return null;

        ReturnBerth? found = null;
        var query = EntityQueryEnumerator<StoredBerthComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var berth, out var xform))
        {
            if (berth.BerthKey != stored.BerthKey || !TryComp<StrategicOutpostComponent>(xform.ParentUid, out var site))
                continue;

            var candidate = new ReturnBerth(xform.ParentUid, uid, site.OwnershipRevision);
            if (found != null || !IsCurrentBerth(stored, candidate))
                return null;
            found = candidate;
        }
        return found;
    }

    internal bool IsCurrentBerth(StoredCharacter stored, ReturnBerth target) => stored.ServerId == ServerId &&
        IsCurrentBerth(target, stored.PersistenceKey, stored.CompanyId, stored.BerthKey, stored.Kind);

    private bool IsCurrentBerth(ReturnBerth target, string key, string company, Guid berthKey, string kind)
    {
        var (grid, uid, revision) = target;
        return CustodyAllowed(key) &&
            !TerminatingOrDeleted(grid) && !EntityManager.IsQueuedForDeletion(grid) &&
            TryComp<PersistentPoiComponent>(grid, out var poi) && poi.ReadyToSave && poi.PersistGrid &&
            poi.PersistenceKey == key && TryComp<StrategicOutpostComponent>(grid, out var site) &&
            site.Control == SectorControl.Controlled && site.Owner?.Id == company && site.OwnershipRevision == revision &&
            !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid) && !IsPaused(uid) &&
            TryComp<StoredBerthComponent>(uid, out var berth) && berth.BerthKey == berthKey &&
            berth.Kind == kind && Transform(uid) is { Anchored: true } xform && xform.ParentUid == grid &&
            !HasComp<CryoSleepFallbackComponent>(uid) && !IsTransient(uid);
    }

    internal Task<bool?> StoreOccupant(NetUserId account, Guid character, string company,
        Entity<StoredBerthComponent> berth, string payload, Func<bool> stillReserved)
    {
        var grid = Transform(berth).ParentUid;
        if (!TryComp<PersistentPoiComponent>(grid, out var poi) || !TryComp<StrategicOutpostComponent>(grid, out var site) ||
            !CustodyAllowed(poi.PersistenceKey))
            return Task.FromResult<bool?>(false);

        if (berth.Comp.BerthKey == Guid.Empty)
            berth.Comp.BerthKey = Guid.NewGuid();
        var body = new SectorCharacterCustody
        {
            CharacterKey = character,
            ServerId = ServerId,
            PersistenceKey = poi.PersistenceKey,
            BerthKey = berth.Comp.BerthKey,
            Kind = berth.Comp.Kind,
            CompanyId = company,
            BodyPayload = payload,
            PayloadVersion = 1,
        };
        var storage = new PendingStorage(account, berth, body, site.OwnershipRevision, stillReserved);
        if (!CanCommitStorage(storage, grid))
            return Task.FromResult<bool?>(false);

        var result = SaveAsync(body.ServerId, (grid, poi, site), _saves, storage);
        _saves = Task.WhenAll(_saves, result);
        return result;
    }
}
