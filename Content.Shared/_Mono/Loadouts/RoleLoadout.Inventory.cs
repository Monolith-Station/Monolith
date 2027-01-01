using System.Linq;
using Content.Shared.Roles;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared.Preferences.Loadouts;

[Serializable, NetSerializable, DataDefinition]
public partial record struct LoadoutPlacement(
    [property: DataField] string Item,
    [property: DataField] int Index,
    [property: DataField] string Slot,
    [property: DataField] int Rotation = -1,
    [property: DataField] int X = 0,
    [property: DataField] int Y = 0)
{
    public bool Purchased => Index is -1 or -2;
    public bool Uplink => Index == -2;
    public bool InGrid => Rotation >= 0;
}

public sealed partial class RoleLoadout
{
    [DataField]
    public List<LoadoutPlacement> InventoryLayout = new();

    public bool HasSupplyBoxes(IPrototypeManager prototypes)
    {
        foreach (var group in SelectedLoadouts.Values)
        foreach (var selection in group)
        {
            if (!prototypes.TryIndex(selection.Prototype, out var option))
                continue;
            if (ContainsBoxes(option) || prototypes.TryIndex(option.StartingGear, out var gear) && ContainsBoxes(gear))
                return true;
        }
        return false;

        static bool ContainsBoxes(IEquipmentLoadout gear) =>
            gear.Storage.Values.Any(items => items != null && items.Any(LoadoutInventory.IsSupplyBox));
    }

    private void ValidateInventory(HumanoidCharacterProfile profile, ICommonSession? session, IDependencyCollection collection)
    {
        if (InventoryLayout.Count == 0)
            return;

        var prototypes = collection.Resolve<IPrototypeManager>();
        if (InventoryLayout.Count > LoadoutInventory.MaxPlacements ||
            !Role.Id.StartsWith("Job", StringComparison.Ordinal) ||
            !prototypes.TryIndex<JobPrototype>(Role.Id[3..], out var job) || !job.SetPreference || job.JobEntity != null)
        {
            InventoryLayout.Clear();
            return;
        }

        var shop = InventoryLayout.Any(p => p.Purchased)
            ? LoadoutShopPrototype.GetOffers(job, this, profile, session, collection)
            : null;
        var inventory = LoadoutInventory.ForProfile(job, this, profile, collection);
        inventory.Arrange(InventoryLayout, shop);
        InventoryLayout = inventory.Save();
    }
}
