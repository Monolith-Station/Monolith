using Content.Shared.Clothing;
using Content.Shared.Item;
using Content.Shared.Roles;
using Content.Shared.Storage.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Shared.Preferences.Loadouts;

[Prototype]
public sealed partial class LoadoutShopPrototype : IPrototype
{
    private static ProtoId<LoadoutShopPrototype> DefaultShop = "Default";
    [IdDataField] public string ID { get; private set; } = string.Empty;
    [DataField(required: true)] public List<EntProtoId> CommonFills = new();
    [DataField(required: true)] public Dictionary<EntProtoId, int> Prices = new();
    [DataField] public List<EntProtoId> DirectOffers = new();
    [DataField] public int MaxPurchases;
    [DataField] public HashSet<ProtoId<JobPrototype>> Jobs = new();
    [DataField] public HashSet<ProtoId<JobPrototype>> BlacklistedJobs = new();
    [DataField] public List<ProtoId<DepartmentPrototype>> Departments = new();

    private bool AppliesTo(ProtoId<JobPrototype> job, IPrototypeManager prototypes)
    {
        if (Jobs.Contains(job))
            return true;

        foreach (var department in Departments)
        {
            if (prototypes.TryIndex(department, out var prototype) && prototype.Roles.Contains(job))
                return true;
        }
        return false;
    }

    public static LoadoutOffers GetOffers(JobPrototype job, RoleLoadout loadout, HumanoidCharacterProfile profile,
        ICommonSession? session, IDependencyCollection collection)
    {
        var prototypes = collection.Resolve<IPrototypeManager>();
        if (!job.SetPreference || job.JobEntity != null || loadout.Role != LoadoutSystem.GetJobPrototype(job.ID) ||
            !prototypes.TryIndex(loadout.Role, out var role) || !role.AllowInventoryPurchases)
            return new LoadoutOffers(0);

        var factory = collection.Resolve<IComponentFactory>();
        var shop = prototypes.Index(DefaultShop);
        var offers = new LoadoutOffers(shop.MaxPurchases);
        var seen = new HashSet<EntProtoId>();
        if (!shop.BlacklistedJobs.Contains(job.ID))
        {
            foreach (var item in shop.DirectOffers)
                AddOffer(shop, item);
            foreach (var fill in shop.CommonFills)
                AddFill(fill, null);
        }
        if (prototypes.TryIndex(job.StartingGear, out var gear))
        {
            AddGear(gear, null);
            offers.Uplink = LoadoutUplink.Find(gear, prototypes, factory);
            offers.Uplink?.Populate(job, prototypes, factory, collection.Resolve<IEntityManager>().System<SharedLoadoutUplinkSystem>());
        }
        foreach (var groupId in role.Groups)
        {
            if (!prototypes.TryIndex(groupId, out var group))
                continue;

            AddGroup(group);
            foreach (var sub in group.Subgroups)
            {
                if (prototypes.TryIndex(sub, out var subgroup))
                    AddGroup(subgroup);
            }
        }

        foreach (var extra in prototypes.EnumeratePrototypes<LoadoutShopPrototype>())
        {
            if (extra == shop || !extra.AppliesTo(job.ID, prototypes))
                continue;

            foreach (var item in extra.DirectOffers)
                AddOffer(extra, item);
            foreach (var fill in extra.CommonFills)
                AddFill(fill, null, extra);
        }

        return offers;

        void AddGroup(LoadoutGroupPrototype group)
        {
            foreach (var id in group.Loadouts)
            {
                if (!prototypes.TryIndex(id, out var option))
                    continue;
                AddGear(option, option);
                if (prototypes.TryIndex(option.StartingGear, out var starting))
                    AddGear(starting, option);
            }
        }

        void AddGear(IEquipmentLoadout source, LoadoutPrototype? option)
        {
            foreach (var item in source.Equipment.Values)
                AddFill(item, option);
            foreach (var item in source.Inhand)
                AddFill(item, option);
            foreach (var items in source.Storage.Values)
            {
                if (items == null)
                    continue;
                foreach (var item in items)
                    AddFill(item, option);
            }
        }

        void AddFill(EntProtoId id, LoadoutPrototype? option, LoadoutShopPrototype? extra = null)
        {
            if ((extra == null && seen.Contains(id)) || !prototypes.TryIndex(id, out var container) ||
                !container.TryComp<StorageFillComponent>(out var fill, factory) ||
                option != null && !loadout.IsValid(profile, session, option.ID, collection, out _))
                return;

            if (extra == null)
                seen.Add(id);
            foreach (var entry in fill.Contents)
            {
                if (entry.PrototypeId is { } item && entry.SpawnProbability == 1 && entry.GroupId == null && entry.Amount > 0)
                    AddOffer(extra ?? shop, item);
            }
        }

        void AddOffer(LoadoutShopPrototype source, EntProtoId item)
        {
            if (source.Prices.TryGetValue(item, out var price) && price > 0 &&
                prototypes.TryIndex(item, out var proto) && !proto.Abstract && proto.TryComp<ItemComponent>(out _, factory) &&
                (!offers.Prices.TryGetValue(item, out var current) || price < current))
                offers.Prices[item] = price;
        }
    }
}

public sealed class LoadoutOffers(int limit)
{
    public int Limit { get; } = limit;
    public LoadoutUplink? Uplink;
    public Dictionary<EntProtoId, int> Prices { get; } = new();
}
