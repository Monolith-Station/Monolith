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
        int Changes, Func<bool> StillReserved);

    private Dictionary<EntityUid, int> _custodyChanges = new();

    private bool CustodyAllowed(string key) => _inRound && !_wipedAll && !string.IsNullOrWhiteSpace(key) &&
        !_skipSave.Contains(key) && _ticker.CurrentPreset?.DisablePoiSaving != true;

    internal void ControlChanged(EntityUid grid, string? displacedCompany)
    {
        if (!TryComp<PersistentPoiComponent>(grid, out var poi) || !poi.PersistGrid || !poi.ReadyToSave ||
            !CustodyAllowed(poi.PersistenceKey))
            return;

        _custodyChanges[grid] = _custodyChanges.GetValueOrDefault(grid) + 1;
        if (displacedCompany != null)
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
        return CustodyAllowed(body.PersistenceKey) && body.ServerId == ServerId &&
            _custodyChanges.GetValueOrDefault(grid) == storage.Changes &&
            !TerminatingOrDeleted(grid) && !EntityManager.IsQueuedForDeletion(grid) &&
            TryComp<PersistentPoiComponent>(grid, out var poi) && poi.ReadyToSave && poi.PersistGrid &&
            poi.PersistenceKey == body.PersistenceKey && TryComp<StrategicOutpostComponent>(grid, out var site) &&
            site.Control == SectorControl.Controlled && site.Owner?.Id == body.CompanyId &&
            !TerminatingOrDeleted(storage.Berth) && !EntityManager.IsQueuedForDeletion(storage.Berth) &&
            TryComp<StoredBerthComponent>(storage.Berth, out var berth) && berth.BerthKey == body.BerthKey &&
            berth.Kind == body.Kind && Transform(storage.Berth) is { Anchored: true } xform && xform.ParentUid == grid &&
            !HasComp<CryoSleepFallbackComponent>(storage.Berth) && !IsTransient(storage.Berth) && storage.StillReserved();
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
        var storage = new PendingStorage(account, berth, body, _custodyChanges.GetValueOrDefault(grid), stillReserved);
        if (!CanCommitStorage(storage, grid))
            return Task.FromResult<bool?>(false);

        var result = SaveAsync(body.ServerId, (grid, poi, site), _saves, storage);
        _saves = Task.WhenAll(_saves, result);
        return result;
    }
}
