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
    private sealed record PendingStorage(NetUserId Account, string ProfileCompany, EntityUid Berth, SectorCharacterCustody Body,
        uint OwnershipRevision, Func<bool> StillReserved);

    private bool CustodyAllowed(string key) => _inRound && !_wipedAll && !string.IsNullOrWhiteSpace(key) &&
        !_skipSave.Contains(key) && _ticker.CurrentPreset?.DisablePoiSaving != true;

    internal bool CanAccessStorage(string key, string server) => server == ServerId && CustodyAllowed(key);

    internal bool CanUseBerth(EntityUid uid, string company, out string key) => BerthSleepBlock(uid, company, out key) == null;

    internal bool IsAtStorageOutpost(EntityUid uid) => TryComp<TransformComponent>(uid, out var xform) &&
        xform.GridUid is { } grid && TryComp<PersistentPoiComponent>(grid, out var poi) && poi.PersistGrid &&
        HasComp<StrategicOutpostComponent>(grid);

    internal string? BerthSleepBlock(EntityUid uid, string company, out string key)
    {
        key = string.Empty;
        if (_ticker.CurrentPreset?.DisablePoiSaving == true)
            return "strategic-sleep-block-preset";
        if (!TryComp<StoredBerthComponent>(uid, out var berth) || !IsAtStorageOutpost(uid))
            return "strategic-sleep-block-outpost";

        var transform = Transform(uid);
        if (!transform.Anchored || transform.GridUid != transform.ParentUid)
            return "strategic-sleep-block-anchor";
        var grid = transform.ParentUid;
        var poi = Comp<PersistentPoiComponent>(grid);
        var site = Comp<StrategicOutpostComponent>(grid);
        key = poi.PersistenceKey;
        if (!CustodyAllowed(key) || !poi.ReadyToSave)
            return "strategic-sleep-block-save";
        if (site.Control != SectorControl.Controlled || site.Owner?.Id != company)
            return "strategic-sleep-block-owner";

        return IsCurrentBerth(new ReturnBerth(grid, uid, site.OwnershipRevision), key, company, berth.BerthKey, berth.Kind)
            ? null
            : "strategic-sleep-block-berth";
    }

    internal async Task<string?> CheckBerthOccupancy(EntityUid uid)
    {
        if (!TryComp<StoredBerthComponent>(uid, out var berth) ||
            !TryComp<PersistentPoiComponent>(Transform(uid).ParentUid, out var poi))
            return "strategic-sleep-block-berth";

        var key = berth.BerthKey;
        if (key == Guid.Empty)
            return null;

        var site = poi.PersistenceKey;
        var server = ServerId;
        try
        {
            await _saves;
            return await _db.IsBerthOccupiedAsync(server, site, key) ? "strategic-sleep-block-occupied" : null;
        }
        catch (Exception e)
        {
            Log.Warning($"Failed to check berth occupancy at '{site}': {e.GetType().Name}.");
            return "strategic-sleep-block-save";
        }
    }

    internal void Captured(EntityUid grid, string displacedCompany)
    {
        if (!TryComp<PersistentPoiComponent>(grid, out var poi) || !poi.PersistGrid ||
            !poi.ReadyToSave || !CustodyAllowed(poi.PersistenceKey))
            return;

        _saves = ClearBedsAsync(_saves, ServerId, poi.PersistenceKey, grid, displacedCompany);
    }

    private async Task ClearBedsAsync(Task previous, string server, string key, EntityUid grid, string company)
    {
        try
        {
            await previous;
            var count = await _db.RemoveBedOccupantsAsync(server, key, company);
            EntityManager.System<SectorCharacterCustodySystem>().Invalidate(server, key, company);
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

    internal enum DeliveryResult : byte
    {
        NotReady,
        HandoffFailed,
        Delivered,
        Discarded,
        Uncertain,
    }

    internal async Task<DeliveryResult> DeliverBody(CharacterClaim claim, Func<bool> ready, Func<bool, DeliveryResult> resolve)
    {
        var previous = _saves;
        var fence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _saves = fence.Task;
        try
        {
            await previous;
            if (!ready())
                return DeliveryResult.NotReady;
            var confirmed = false;
            try
            {
                if (!await _db.AdvanceClaimAsync(claim, ClaimStep.Handoff))
                    return DeliveryResult.HandoffFailed;
                confirmed = ready();
            }
            catch (Exception e)
            {
                Log.Error($"Stored character handoff failed: {e.GetType().Name}.");
            }
            try
            {
                var result = resolve(confirmed);
                if (result != DeliveryResult.Discarded)
                    return result;
            }
            catch (Exception e)
            {
                Log.Error($"Stored character delivery failed: {e.GetType().Name}.");
                return DeliveryResult.Uncertain;
            }
            try
            {
                if (await _db.AdvanceClaimAsync(claim, ClaimStep.AbortBeforeDelivery))
                    return DeliveryResult.Discarded;
            }
            catch (Exception e)
            {
                Log.Error($"Stored character handoff abort failed: {e.GetType().Name}.");
            }
            return DeliveryResult.HandoffFailed;
        }
        finally
        {
            fence.SetResult();
        }
    }

    internal async Task FenceCustody(Func<Task> operation)
    {
        var previous = _saves;
        var fence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _saves = fence.Task;
        try
        {
            await previous;
            await operation();
        }
        finally
        {
            fence.SetResult();
        }
    }

    internal ReturnBerth? FindReturnBerth(StoredCharacter stored)
    {
        if (!CustodyAllowed(stored.PersistenceKey) || _gridFallbacks.ContainsKey(stored.PersistenceKey) ||
            stored.ServerId != ServerId || stored.State != "stored" || stored.PayloadVersion != 1 || stored.BerthKey == Guid.Empty)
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

    internal Task<bool?> StoreOccupant(NetUserId account, Guid character, string company, string profileCompany,
        Entity<StoredBerthComponent> berth, string payload, Func<bool> stillReserved, out SectorCharacterCustody? attempt)
    {
        attempt = null;
        var grid = Transform(berth).ParentUid;
        if (!TryComp<PersistentPoiComponent>(grid, out var poi) || !poi.ReadyToSave ||
            !TryComp<StrategicOutpostComponent>(grid, out var site) || !CustodyAllowed(poi.PersistenceKey))
            return Task.FromResult<bool?>(false);

        if (berth.Comp.BerthKey == Guid.Empty)
            berth.Comp.BerthKey = Guid.NewGuid();
        var body = attempt = new SectorCharacterCustody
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
        var storage = new PendingStorage(account, profileCompany, berth, body, site.OwnershipRevision, stillReserved);
        if (!CanCommitStorage(storage, grid))
            return Task.FromResult<bool?>(false);

        var result = SaveAsync(body.ServerId, (grid, poi, site), _saves, storage);
        _saves = Task.WhenAll(_saves, result);
        return result;
    }
}
