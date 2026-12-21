using Robust.Shared.Map;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    internal bool TryStorePadGuns(Dictionary<string, int> counts, Dictionary<EntityUid, string> candidates)
    {
        if (GetRack(counts) is not { } rack || !ValidRack(rack, counts))
            return false;
        var next = new LoadingRack(new(rack.Guns), rack.Ammo);
        foreach (var (uid, id) in candidates)
        {
            if (!TryCaptureGun(uid, out var item, out _) || item.Proto != id || item.Magazine != null ||
                item.Chamber != null || item.Rounds.Count != 0 || item.VirtualCount != 0)
                return false;
            next.Guns.Add(item);
        }

        SetRack(counts, next);
        foreach (var (uid, id) in candidates)
        {
            counts[id] = counts.GetValueOrDefault(id) + 1;
            QueueDel(uid);
            ReleaseGunSnapshot(uid);
        }
        return true;
    }

    internal bool TryWithdrawPadGun(Dictionary<string, int> counts, LoadingRack rack, string id, EntityCoordinates coords)
    {
        var index = rack.Guns.FindIndex(gun => gun.Proto == id);
        if (index < 0 || !ValidRack(rack, counts))
            return false;
        var uid = SpawnAttachedTo(id, coords);
        _transform.Unanchor(uid);
        var committed = false;
        try
        {
            if (Transform(uid).Anchored || !TryApplyGun(uid, rack.Guns[index], out _) || !ReferenceEquals(GetRack(counts), rack))
                return false;
            var next = new LoadingRack(new(rack.Guns), rack.Ammo);
            next.Guns.RemoveAt(index);
            if (!TakeGun(counts, id))
                return false;
            SetRack(counts, next);
            committed = true;
            return true;
        }
        finally
        {
            if (!committed)
                Del(uid);
        }
    }
}
