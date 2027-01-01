using Content.Server._Mono.SpaceArtillery.Components;
using Content.Server.Construction.Components;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared.Actions;
using Content.Shared.Atmos.Components;
using Content.Shared.Containers;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Explosion.Components;
using Content.Shared.Stacks;
using Content.Shared.Tag;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Whitelist;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private EntityWhitelistSystem _loadingWhitelist = default!;
    [Dependency] private SharedContainerSystem _armContainers = default!;

    private const string ArmError = "drydock-loadout-changed";
    private const string ArmMagazine = "gun_magazine";
    private const string ArmChamber = "gun_chamber";

    private bool IsArmGun(EntityPrototype proto)
    {
        return proto.HasComp<GunComponent>(Factory) &&
               (proto.HasComp<SpaceArtilleryComponent>(Factory) || proto.HasComp<HardpointAnchorableOnlyComponent>(Factory));
    }

    private static bool IsArtilleryTag(string tag)
    {
        return tag is "Magazine20mm" or "Magazine30mm" or "Magazine35mm" or "Magazine40mm" or "Magazine57mm"
            or "Magazine90mm" or "Magazine140mm" or "20mmCartridge" or "30mmCartridge" or "35mmCartridge"
            or "57mmCartridge" or "90mmCartridge" or "120mmCartridge" or "140mmCartridge" or "220mmCartridge"
            or "255mmCartridge" or "150mmShell" or "R300Shell" or "CharonSlug" or "VanykCartridge"
            or "VanykCartridgeUnguided" or "VanykMagazine" or "MissileCartridge50mm" or "MissileMagazine50mm"
            or "TovekCartridge" or "Asm220Torpedo" or "SandboxCruiseMissiles" or "LightFighterOrdinance"
            or "VanquisherMagazine" or "MissileCartridge250mm" or "PaladinMagazine" or "SunnyCartridge" or "SunnyMagazine";
    }

    private bool IsArmSpare(EntityPrototype proto)
    {
        if (proto.HasComp<GunComponent>(Factory))
            return false;

        if (proto.TryComp<TagComponent>(out var tags, Factory))
        {
            foreach (var tag in tags.Tags)
            {
                if (IsArtilleryTag(tag.Id))
                    return true;
            }
        }

        if (proto.TryComp<BallisticAmmoProviderComponent>(out var ammo, Factory) && ammo.Whitelist?.Tags is { } allowed)
        {
            foreach (var tag in allowed)
            {
                if (IsArtilleryTag(tag.Id))
                    return true;
            }
        }
        return false;
    }

    private bool LoadingSlotAccepts(EntityPrototype host, string slot, EntityPrototype item)
    {
        if (!host.TryComp<ItemSlotsComponent>(out var slots, Factory))
            return false;

        IReadOnlyDictionary<string, ItemSlot> definitions = slots.Slots;
        return definitions.TryGetValue(slot, out var spec) &&
               _loadingWhitelist.CheckPrototype(item, spec.Blacklist, spec.Whitelist);
    }

    private bool ArmRoundFits(BallisticAmmoProviderComponent provider, EntityPrototype round)
    {
        return provider.IgnoreWhitelist || provider.Whitelist != null &&
               _loadingWhitelist.CheckPrototype(round, null, provider.Whitelist);
    }

    private bool CanLoadAmmo(string gun, LoadItem ammo)
    {
        if (!_prototypes.TryIndex<EntityPrototype>(gun, out var host) || host.Abstract || !IsArmGun(host) ||
            !_prototypes.TryIndex<EntityPrototype>(ammo.Proto, out var product) || !IsArmSpare(product) ||
            !ValidArmItem(ammo, product) || ammo.Spent)
            return false;

        if (product.HasComp<BallisticAmmoProviderComponent>(Factory))
            return LoadingSlotAccepts(host, ArmMagazine, product);

        return host.TryComp<BallisticAmmoProviderComponent>(out var provider, Factory) &&
               provider.Capacity > 0 && ArmRoundFits(provider, product);
    }

    internal LoadItem ResetInvalidPersistedArmItem(LoadItem item)
    {
        if (item == null || item.Count != 1 || !EngineeringPrototype(item.Proto, out var proto) || ValidArmItem(item, proto))
            return item!;

        var reset = BuildArmDefaults(proto, 0);
        return reset != null && ValidArmItem(reset, proto) ? reset : item;
    }

    private LoadItem? BuildArmDefaults(EntityPrototype proto, int depth)
    {
        if (depth > 3 || proto.Abstract)
            return null;

        proto.TryComp<BallisticAmmoProviderComponent>(out var provider, Factory);
        proto.TryComp<ChamberMagazineAmmoProviderComponent>(out var chamber, Factory);
        proto.TryComp<ContainerFillComponent>(out var fill, Factory);
        var rounds = new List<LoadItem>();
        if (provider != null && fill != null && fill.Containers.TryGetValue("ballistic-ammo", out var startingRounds))
        {
            foreach (var id in startingRounds)
            {
                if (!EngineeringPrototype(id.Id, out var round) || BuildArmDefaults(round, depth + 1) is not { } entry)
                    return null;
                rounds.Add(entry);
            }
        }

        if (!TryStartingSlot(ArmMagazine, out var magazine) || !TryStartingSlot(ArmChamber, out var shot))
            return null;

        var ammo = provider?.Proto?.Id;
        var infinite = provider?.InfiniteUnspawned == true;
        return new LoadItem
        {
            Proto = proto.ID,
            Count = 1,
            Spent = false,
            VirtualProto = ammo,
            VirtualCount = provider != null && ammo != null && !infinite ? Math.Max(0, provider.Capacity - rounds.Count) : 0,
            Infinite = infinite,
            BoltClosed = chamber?.BoltClosed,
            Magazine = magazine,
            Chamber = shot,
            Rounds = rounds,
        };

        bool TryStartingSlot(string slot, out LoadItem? item)
        {
            item = null;
            if (fill != null && fill.Containers.TryGetValue(slot, out var items) && items.Count > 0)
                return EngineeringPrototype(items[0].Id, out var product) && (item = BuildArmDefaults(product, depth + 1)) != null;

            if (!proto.TryComp<ItemSlotsComponent>(out var slots, Factory))
                return true;
            IReadOnlyDictionary<string, ItemSlot> definitions = slots.Slots;
            if (!definitions.TryGetValue(slot, out var definition) || definition.StartingItem is not { } starting ||
                string.IsNullOrEmpty(starting.Id))
                return true;
            return EngineeringPrototype(starting.Id, out var initial) && (item = BuildArmDefaults(initial, depth + 1)) != null;
        }
    }

    private bool ValidArmItem(LoadItem item, EntityPrototype proto, int depth = 0, bool run = false)
    {
        if (depth > 3 || proto.Abstract || item.Proto != proto.ID || item.Count < 1 || !run && item.Count != 1 ||
            item.Rounds == null || proto.HasComp<StackComponent>(Factory))
            return false;

        var gun = IsArmGun(proto);
        var cartridge = proto.HasComp<CartridgeAmmoComponent>(Factory);
        var ballistic = proto.TryComp<BallisticAmmoProviderComponent>(out var provider, Factory);
        if (gun && depth != 0 || cartridge && (gun || ballistic) || !gun && !cartridge && !ballistic || item.Spent && !cartridge ||
            run && (!cartridge || ballistic) || !gun && (item.Magazine != null || item.Chamber != null))
            return false;

        if (proto.TryComp<ChamberMagazineAmmoProviderComponent>(out var chamber, Factory))
        {
            if (item.BoltClosed.HasValue != chamber.BoltClosed.HasValue)
                return false;
        }
        else if (item.BoltClosed != null || item.Chamber != null)
            return false;

        if (item.Magazine is { } mag &&
            (!_prototypes.TryIndex<EntityPrototype>(mag.Proto, out var magazine) ||
             !magazine.HasComp<BallisticAmmoProviderComponent>(Factory) || !LoadingSlotAccepts(proto, ArmMagazine, magazine) ||
             !ValidArmItem(mag, magazine, depth + 1)))
            return false;

        if (item.Chamber is { } shot &&
            (!_prototypes.TryIndex<EntityPrototype>(shot.Proto, out var round) ||
             !round.HasComp<CartridgeAmmoComponent>(Factory) || !LoadingSlotAccepts(proto, ArmChamber, round) ||
             !ValidArmItem(shot, round, depth + 1)))
            return false;

        if (provider == null)
            return !item.Infinite && item.VirtualProto == null && item.VirtualCount == 0 && item.Rounds.Count == 0;

        if (item.Infinite != provider.InfiniteUnspawned || item.VirtualProto != provider.Proto?.Id ||
            item.VirtualCount < 0 || item.VirtualCount > provider.Capacity || item.Infinite && item.VirtualCount != 0 ||
            item.VirtualProto == null && (item.Infinite || item.VirtualCount > 0) ||
            item.VirtualProto != null && (!_prototypes.TryIndex<EntityPrototype>(item.VirtualProto, out var template) || template.Abstract))
            return false;

        var remaining = provider.Capacity - (item.Infinite ? 0 : item.VirtualCount);
        foreach (var entry in item.Rounds)
        {
            if (entry == null || entry.Count > remaining || !_prototypes.TryIndex<EntityPrototype>(entry.Proto, out var ammo) ||
                !ArmRoundFits(provider, ammo) || !ValidArmItem(entry, ammo, depth + 1, true))
                return false;
            remaining -= entry.Count;
        }
        return true;
    }

    private bool TryCaptureGun(EntityUid gun, out LoadItem item, out string error)
    {
        error = ArmError;
        item = default!;
        if (MetaData(gun).EntityPrototype is not { } proto || !IsArmGun(proto) ||
            !TryReadArmItem(gun, out item) || !ValidArmItem(item, proto))
            return false;
        error = string.Empty;
        return true;
    }

    private bool TryReadArmItem(EntityUid uid, out LoadItem item, int depth = 0)
    {
        item = default!;
        if (depth > 3 || TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) ||
            MetaData(uid).EntityPrototype is not { } proto || HasComp<ActiveTimerTriggerComponent>(uid) ||
            TryComp<FlammableComponent>(uid, out var fire) && fire.OnFire)
            return false;

        if ((depth > 0 || SupplyOffer(proto.ID, out var offer) && offer.Kind == "Gun") &&
            (!SupplyIntact(uid) || !CleanAmmoChildren(uid)))
            return false;
        if (!TryReadArmSlot(uid, ArmMagazine, depth, out var magazine) ||
            !TryReadArmSlot(uid, ArmChamber, depth, out var chamber))
            return false;

        var rounds = new List<LoadItem>();
        if (TryComp<BallisticAmmoProviderComponent>(uid, out var provider))
        {
            if (provider.Container.Owner != uid || !_armContainers.TryGetContainer(uid, provider.Container.ID, out var actual) ||
                actual != provider.Container || provider.Entities.Count != provider.Container.ContainedEntities.Count ||
                provider.Entities.Count > provider.Capacity)
                return false;

            if (provider.Entities.Count > 0)
            {
                var contained = new HashSet<EntityUid>(provider.Container.ContainedEntities);
                foreach (var round in provider.Entities)
                {
                    if (!contained.Remove(round) || !SupplyIntact(round) || !OnlySupplyChildren(round) ||
                        Transform(round).ParentUid != uid || !TryComp<CartridgeAmmoComponent>(round, out var cartridge) ||
                        !provider.IgnoreWhitelist && _loadingWhitelist.IsWhitelistFailOrNull(provider.Whitelist, round))
                        return false;
                    if (rounds.Count > 0 && rounds[^1] is { } previous && previous.Spent == cartridge.Spent &&
                        previous.Proto == MetaData(round).EntityPrototype?.ID)
                    {
                        rounds[^1] = previous with { Count = previous.Count + 1 };
                        continue;
                    }
                    if (!TryReadArmItem(round, out var shot, depth + 1))
                        return false;
                    AppendArmRound(rounds, shot);
                }
            }
        }

        if (TryComp<ContainerManagerComponent>(uid, out var manager))
        {
            foreach (var (id, container) in manager.Containers)
            {
                if (container.ContainedEntities.Count == 0 || container == provider?.Container ||
                    id is ArmMagazine or ArmChamber or ActionsContainerComponent.ContainerId)
                    continue;
                if (id is (MachineFrameComponent.BoardContainerName or MachineFrameComponent.PartContainerName) &&
                    HasComp<MachineComponent>(uid))
                    continue;
                return false;
            }
        }

        item = new LoadItem
        {
            Proto = proto.ID,
            Count = 1,
            Spent = CompOrNull<CartridgeAmmoComponent>(uid)?.Spent == true,
            VirtualProto = provider?.Proto?.Id,
            VirtualCount = provider is { InfiniteUnspawned: false } ? provider.UnspawnedCount : 0,
            Infinite = provider?.InfiniteUnspawned == true,
            BoltClosed = CompOrNull<ChamberMagazineAmmoProviderComponent>(uid)?.BoltClosed,
            Magazine = magazine,
            Chamber = chamber,
            Rounds = rounds,
        };
        return true;
    }

    private bool TryReadArmSlot(EntityUid uid, string id, int depth, out LoadItem? item)
    {
        item = null;
        if (!_armContainers.TryGetContainer(uid, id, out var container))
            return true;
        if (container is not ContainerSlot slot)
            return false;
        if (slot.ContainedEntity is not { } child)
            return true;
        if (Transform(child).ParentUid != uid || !_slots.TryGetSlot(uid, id, out var spec) ||
            spec.ContainerSlot != slot || !_loadingWhitelist.CheckBoth(child, spec.Blacklist, spec.Whitelist) ||
            !TryReadArmItem(child, out var saved, depth + 1))
            return false;
        item = saved;
        return true;
    }

    private static void AppendArmRound(List<LoadItem> rounds, LoadItem shot)
    {
        if (rounds.Count > 0 && rounds[^1] is { } last && last.Proto == shot.Proto && last.Spent == shot.Spent)
            rounds[^1] = last with { Count = last.Count + shot.Count };
        else
            rounds.Add(shot);
    }
}
