using System.Linq;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Tag;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Whitelist;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Shipyard;

internal sealed partial class VesselReferenceCatalog
{
    [Dependency] private IComponentFactory _factory = default!;

    internal sealed record WeaponFeed(EntityPrototype? Magazine, int? Capacity, AmmunitionEntry? Default);

    internal sealed class AmmunitionEntry(EntityPrototype round, EntityPrototype projectile)
    {
        public EntityPrototype Round = round;
        public EntityPrototype Projectile = projectile;
        public SortedSet<string> Weapons = new(StringComparer.CurrentCultureIgnoreCase);
    }

    public Dictionary<EntityPrototype, WeaponFeed> Feeds { get; } = new();
    public Dictionary<EntityPrototype, AmmunitionEntry> Ammunition { get; } = new();
    public EquipmentCategory? AmmoCategory { get; private set; }

    private void IndexAmmunition(List<EntityPrototype> sources, EntityCategoryPrototype hidden)
    {
        var byTag = new Dictionary<ProtoId<TagPrototype>, List<EntityPrototype>>();
        foreach (var source in sources)
        {
            if (!source.TryComp<TagComponent>(out var tagComponent, _factory))
                continue;

            foreach (var tag in tagComponent.Tags)
            {
                if (!byTag.TryGetValue(tag, out var tagged))
                    byTag[tag] = tagged = new List<EntityPrototype>();
                tagged.Add(source);
            }
        }

        var byShot = new Dictionary<EntityPrototype, AmmunitionEntry>();
        foreach (var category in _loadoutCategories)
        foreach (var weapon in category.Items)
        {
            if (!weapon.HasComp<GunComponent>(_factory) || Feeds.ContainsKey(weapon))
                continue;

            AmmunitionEntry? Register(EntProtoId? id)
            {
                if (id == null || !_protos.TryIndex(id.Value, out var round) || round.Categories.Contains(hidden))
                    return null;

                var shot = round;
                if (round.TryComp<CartridgeAmmoComponent>(out var cartridge, _factory) &&
                    (!_protos.TryIndex(cartridge.Prototype, out shot) || shot.Categories.Contains(hidden)))
                    return null;

                if (!byShot.TryGetValue(shot, out var entry))
                    byShot[shot] = entry = new AmmunitionEntry(round, shot);
                else if (entry.Round == shot)
                    entry.Round = round;
                entry.Weapons.Add(weapon.Name);
                return entry;
            }

            AmmunitionEntry? RegisterProvider(BallisticAmmoProviderComponent provider)
            {
                foreach (var round in Tagged(provider.Whitelist, byTag))
                {
                    if (round.HasComp<CartridgeAmmoComponent>(_factory) || round.HasComp<AmmoComponent>(_factory))
                        Register(round);
                }
                return Register(provider.Proto);
            }

            EntityPrototype? magazine = null;
            int? capacity = null;
            AmmunitionEntry? standard = null;
            if (weapon.TryComp<HitscanBatteryAmmoProviderComponent>(out var hitscan, _factory))
                standard = Register(hitscan.HitscanEntityProto);
            else if (weapon.TryComp<ProjectileBatteryAmmoProviderComponent>(out var battery, _factory))
                standard = Register(battery.Prototype);
            else if (weapon.TryComp<BasicEntityAmmoProviderComponent>(out var basic, _factory))
            {
                standard = Register(basic.Proto);
                capacity = basic.Capacity;
            }
            else
            {
                if (weapon.TryComp<ItemSlotsComponent>(out var slots, _factory))
                {
                    IReadOnlyDictionary<string, ItemSlot> equipment = slots.Slots;
                    if (equipment.TryGetValue("gun_magazine", out var slot))
                    {
                        if (slot.StartingItem is { } start && _protos.TryIndex(start, out var initial) && !initial.Categories.Contains(hidden))
                            magazine = initial;
                        foreach (var candidate in Tagged(slot.Whitelist, byTag))
                        {
                            if (candidate != magazine && candidate.TryComp<BallisticAmmoProviderComponent>(out var loader, _factory))
                                RegisterProvider(loader);
                        }
                    }
                }

                if ((magazine ?? weapon).TryComp<BallisticAmmoProviderComponent>(out var provider, _factory))
                {
                    standard = RegisterProvider(provider);
                    if (!provider.InfiniteUnspawned)
                        capacity = provider.Capacity;
                }
            }
            Feeds[weapon] = new WeaponFeed(magazine, capacity, standard);
        }

        if (byShot.Count == 0)
            return;

        foreach (var entry in byShot.Values)
            Ammunition.Add(entry.Round, entry);
        var sorted = Ammunition.Keys.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.ID).ToList();
        AmmoCategory = new EquipmentCategory(_loc.GetString("vessel-reference-category-ammo"), sorted);
        Categories.Add(AmmoCategory);
    }

    private static IEnumerable<EntityPrototype> Tagged(EntityWhitelist? whitelist,
        Dictionary<ProtoId<TagPrototype>, List<EntityPrototype>> byTag)
    {
        if (whitelist?.Tags == null)
            yield break;

        foreach (var tag in whitelist.Tags)
        {
            if (!byTag.TryGetValue(tag, out var matches))
                continue;
            foreach (var match in matches)
                yield return match;
        }
    }
}
