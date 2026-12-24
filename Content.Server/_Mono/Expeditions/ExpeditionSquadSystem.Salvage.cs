using Content.Shared.Item;
using Content.Shared.Physics;
using Content.Shared.Storage;
using Content.Shared.Whitelist;
using Robust.Shared.Player;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class ExpeditionScavengerComponent : Component
{
    [DataField(required: true)]
    public EntityWhitelist Loot = new();

    [DataField(required: true)]
    public TimeSpan Interval;

    [DataField(required: true)]
    public float Reach;

    public TimeSpan NextSearch;
}

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    private HashSet<Entity<ItemComponent>> _looseItems = new();

    internal void Scavenge(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionScavengerComponent scavenger)
    {
        var now = _timing.CurTime;
        scavenger.NextSearch = now + scavenger.Interval;
        if (soldier.Contact.IsValid() || soldier.ReportUntil > now || soldier.UnderFireUntil > now ||
            HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) || Blinded(uid) || _hands.GetActiveItem(uid) != null ||
            !_inventory.TryGetSlotEntity(uid, soldier.RigSlot, out var rig) || !TryComp<StorageComponent>(rig, out var bag))
            return;

        var grid = Transform(uid).GridUid;
        if (grid == null)
            return;
        var point = _transform.GetMapCoordinates(uid);
        _looseItems.Clear();
        _lookup.GetEntitiesInRange(point, scavenger.Reach, _looseItems, LookupFlags.Dynamic);
        foreach (var (item, component) in _looseItems)
        {
            if (TerminatingOrDeleted(item) || Transform(item) is not { Anchored: false } xform || xform.ParentUid != grid ||
                !_whitelist.IsValid(scavenger.Loot, item) || !_storage.CanInsert(rig.Value, item, out _, bag, component) ||
                !_interaction.InRangeUnobstructed(uid, item, scavenger.Reach, CollisionGroup.Impassable) ||
                !_hands.TryPickup(uid, item))
                continue;

            if (!_storage.Insert(rig.Value, item, out _, user: uid, storageComp: bag))
                _hands.TryDrop(uid, item);
            break;
        }
    }
}
