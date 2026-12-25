using Content.Server.Medical.Components;
using Content.Server.Salvage;
using Content.Shared.Cargo.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Item;
using Content.Shared.Physics;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Storage;
using Content.Shared.Whitelist;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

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

    [DataField(required: true)]
    public Dictionary<string, List<EntProtoId>> Outfit = new();

    [DataField(required: true)]
    public List<EntProtoId> Supplies = new();

    [DataField]
    public string BagSlot = "back";

    [DataField]
    public float AvoidChance;

    [DataField]
    public TimeSpan AvoidTime;

    public TimeSpan NextSearch;
    public TimeSpan ReconsiderContact;
}

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    private HashSet<Entity<ItemComponent>> _looseItems = new();

    private void OutfitScavenger(Entity<ExpeditionSoldierComponent> ent, ExpeditionScavengerComponent scavenger)
    {
        foreach (var (slot, choices) in scavenger.Outfit)
        {
            if (choices.Count != 0)
                Equip(ent, _random.Pick(choices), slot);
        }

        if (scavenger.Supplies.Count != 0 && _inventory.TryGetSlotEntity(ent, scavenger.BagSlot, out var bag) &&
            HasComp<StorageComponent>(bag))
            Pack(ent, bag.Value, _random.Pick(scavenger.Supplies));

        if (_hands.GetActiveItem(ent.Owner) is { } gun &&
            EntityManager.System<ItemSlotsSystem>().GetItemOrNull(gun, "gun_magazine") is { } magazine &&
            MetaData(magazine).EntityPrototype is { } prototype)
            ent.Comp.Magazine = prototype.ID;
    }

    internal void ConsiderAvoidance(EntityUid uid, ExpeditionSoldierComponent soldier, TimeSpan now)
    {
        if (!TryComp<ExpeditionScavengerComponent>(uid, out var scavenger) || now < scavenger.ReconsiderContact)
            return;

        scavenger.ReconsiderContact = now + scavenger.AvoidTime;
        if (!_random.Prob(scavenger.AvoidChance))
            return;

        if (soldier.DefensiveUntil < scavenger.ReconsiderContact)
            soldier.DefensiveUntil = scavenger.ReconsiderContact;
        soldier.AssaultUntil = default;
        soldier.HeardDoor = null;
        if (soldier.HeardOnly)
            soldier.IncomingUntil = now + soldier.MoveInterval;
        else
            soldier.NextMove = now;
    }

    internal void Scavenge(EntityUid uid, ExpeditionSoldierComponent soldier, ExpeditionScavengerComponent scavenger)
    {
        var now = _timing.CurTime;
        scavenger.NextSearch = now + scavenger.Interval;
        if (soldier.Contact.IsValid() || soldier.ReportUntil > now || soldier.UnderFireUntil > now ||
            HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) || Blinded(uid) || _hands.GetActiveItem(uid) != null ||
            !_inventory.TryGetSlotEntity(uid, scavenger.BagSlot, out var pack) || !TryComp<StorageComponent>(pack, out var bag))
            return;

        var grid = Transform(uid).GridUid;
        if (grid == null)
            return;
        var point = _transform.GetMapCoordinates(uid);
        if (TryComp<SharedDistrictComponent>(grid, out var district) && district.Deadline > now &&
            district.Objectives.TryGetValue(DistrictOrders.Safe, out var safe) &&
            TryComp<DistrictTargetComponent>(safe, out var target) && target.Unlocked &&
            !EntityManager.IsQueuedForDeletion(safe) && point.InRange(_transform.GetMapCoordinates(safe), scavenger.Reach) &&
            _actions.CanInteract(uid, safe) && _actions.CanComplexInteract(uid) &&
            _interaction.InRangeUnobstructed(uid, safe, scavenger.Reach, CollisionGroup.Impassable) &&
            _interaction.InteractHand(uid, safe))
        {
            if (_hands.GetActiveItem(uid) is { } cash && HasComp<CashComponent>(cash) &&
                !_storage.Insert(pack.Value, cash, out _, user: uid, storageComp: bag))
                _hands.TryDrop(uid, cash);
            return;
        }

        _looseItems.Clear();
        _lookup.GetEntitiesInRange(point, scavenger.Reach, _looseItems, LookupFlags.Dynamic);
        EntityUid chosen = default;
        foreach (var (item, component) in _looseItems)
        {
            if (TerminatingOrDeleted(item) || Transform(item) is not { Anchored: false } xform || xform.ParentUid != grid ||
                !_whitelist.IsValid(scavenger.Loot, item) || !_storage.CanInsert(pack.Value, item, out _, bag, component) ||
                !_interaction.InRangeUnobstructed(uid, item, scavenger.Reach, CollisionGroup.Impassable))
                continue;

            chosen = item;
            if (HasComp<HealingComponent>(item))
                break;
        }

        if (chosen.IsValid() && _hands.TryPickup(uid, chosen) &&
            !_storage.Insert(pack.Value, chosen, out _, user: uid, storageComp: bag))
            _hands.TryDrop(uid, chosen);
    }
}
