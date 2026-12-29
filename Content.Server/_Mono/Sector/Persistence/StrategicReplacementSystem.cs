using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using Content.Server.Construction;
using Content.Server.Popups;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.UI;
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Construction.Components;
using Content.Shared.Examine;
using Robust.Shared.ContentPack;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Utility;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class StrategicReplacementSystem : EntitySystem
{
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private FlatpackSystem _flatpacks = default!;
    [Dependency] private PopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<StrategicReplacementBindingComponent, FlatpackUnpackAttemptEvent>(OnUnpackAttempt);
        SubscribeLocalEvent<StrategicReplacementBindingComponent, FlatpackUnpackedEvent>(OnUnpacked);
        SubscribeLocalEvent<StrategicReplacementBindingComponent, ShipRepairStoreQueryEvent>(OnRepairStore);
        SubscribeLocalEvent<StrategicReplacementBindingComponent, ExaminedEvent>(OnExamined);
    }

    public void RegisterRestoredLayout(EntityUid grid, ResPath path)
    {
        if (!_resources.TryContentFileRead(path, out var stream))
            return;

        using (var reader = new StreamReader(stream))
        {
            try
            {
                if (DataNodeParser.ParseYamlStream(reader).Single().Root is not MappingDataNode root ||
                    !root.TryGet<SequenceDataNode>("entities", out var groups))
                    return;

                var offers = _prototypes.EnumeratePrototypes<StrategicReplacementPrototype>()
                    .ToDictionary(offer => offer.Equipment);
                var slots = new Dictionary<EntProtoId, StrategicReplacementSlot>();
                foreach (var node in groups)
                {
                    if (node is MappingDataNode group && group.TryGet<ValueDataNode>("proto", out var proto) &&
                        offers.TryGetValue(new EntProtoId(proto.Value), out var offer) && offer.Price > 0 &&
                        group.TryGet<SequenceDataNode>("entities", out var entries) && entries.Count > 0)
                        slots.Add(offer.Equipment, new StrategicReplacementSlot(offer, entries.Count, []));
                }

                var children = Transform(grid).ChildEnumerator;
                while (children.MoveNext(out var child))
                {
                    if (MetaData(child).EntityPrototype is { } proto && slots.TryGetValue(new EntProtoId(proto.ID), out var slot) &&
                        MatchesSite(child, grid))
                        slot.Equipment.Add(child);
                }

                var hasLoss = false;
                foreach (var slot in slots.Values)
                {
                    slot.Remaining = Math.Max(0, slot.Expected - slot.Equipment.Count);
                    hasLoss |= slot.Remaining > 0;
                }

                if (hasLoss)
                    EnsureComp<StrategicReplacementSiteComponent>(grid).Slots = slots;
            }
            catch (Exception e)
            {
                Log.Error($"Can't compare restored POI {ToPrettyString(grid)} with {path}: {e}");
            }
        }
    }

    public bool MatchesSite(EntityUid equipment, EntityUid grid) =>
        !TryComp(equipment, out StrategicReplacementBindingComponent? binding) || MatchesSite(binding, grid);

    private bool MatchesSite(StrategicReplacementBindingComponent binding, EntityUid grid) =>
        TryReadySite(grid, out var site) && binding.SiteKey == site.PersistenceKey;

    private bool TryReadySite(EntityUid grid, [NotNullWhen(true)] out PersistentPoiComponent? site) =>
        TryComp(grid, out site) && !TerminatingOrDeleted(grid) && site.ReadyToSave && site.PersistGrid &&
        !string.IsNullOrWhiteSpace(site.PersistenceKey);

    public StrategicReplacementOfferDto[] GetOffers(EntityUid source)
    {
        if (!TryReadySite(source, out _))
            return [];

        List<StrategicReplacementOfferDto>? rows = null;
        var query = EntityQueryEnumerator<StrategicReplacementSiteComponent>();
        while (query.MoveNext(out var target, out var site))
        {
            if (!CanOrderFor(source, target))
                continue;

            foreach (var slot in site.Slots.Values)
            {
                if ((target != source && !slot.Offer.RemoteRecovery) || !CanRecover(target, site, slot) ||
                    slot.Packed is { } pack && IsLive(pack) || !_prototypes.TryIndex(slot.Offer.Equipment, out var proto))
                    continue;

                (rows ??= []).Add(new StrategicReplacementOfferDto(slot.Offer.ID, GetNetEntity(target), proto.Name,
                    target == source ? null : MetaData(target).EntityName, slot.Offer.Price));
            }
        }

        return rows == null ? [] : rows.OrderBy(row => row.Destination, StringComparer.Ordinal)
            .ThenBy(row => row.Name, StringComparer.Ordinal).ToArray();
    }

    public string? TryOrder(EntityUid source, EntityUid target, EntityCoordinates delivery, string offerId, int price, int balance)
    {
        if (!TryReadySite(source, out _) || !CanOrderFor(source, target) ||
            !_prototypes.TryIndex<StrategicReplacementPrototype>(offerId, out var offer) || price <= 0 || price != offer.Price ||
            source != target && !offer.RemoteRecovery || !TryFindSlot(target, offer.Equipment, out var site, out var slot) ||
            slot.Packed is { } pending && IsLive(pending) || !CanRecover(target, site, slot, scan: true))
            return "strategic-replacement-unavailable";

        if (balance < offer.Price)
            return "strategic-control-insufficient";

        var pack = _flatpacks.CreateStrategicReplacement(offer.Equipment, delivery);
        var binding = EnsureComp<StrategicReplacementBindingComponent>(pack);
        binding.SiteKey = Comp<PersistentPoiComponent>(target).PersistenceKey;
        binding.SiteName = MetaData(target).EntityName;
        slot.Packed = pack;
        return null;
    }

    private bool CanOrderFor(EntityUid source, EntityUid target) =>
        TryReadySite(target, out _) && HasComp<StrategicOutpostComponent>(target) && Transform(source).MapUid == Transform(target).MapUid;

    private bool IsLive(EntityUid uid) => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);

    private bool InstalledHere(EntityUid uid, EntityUid grid) =>
        IsLive(uid) && Transform(uid).ParentUid == grid && MatchesSite(uid, grid);

    private int CountInstalled(EntityUid grid, StrategicReplacementSlot slot, bool scan)
    {
        var count = 0;
        if (!scan)
        {
            foreach (var uid in slot.Equipment)
            {
                if (InstalledHere(uid, grid))
                    count++;
            }
            return count;
        }

        var children = Transform(grid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (MetaData(child).EntityPrototype?.ID == slot.Offer.Equipment.Id && InstalledHere(child, grid))
                count++;
        }
        return count;
    }

    private bool CanRecover(EntityUid grid, StrategicReplacementSiteComponent site, StrategicReplacementSlot slot, bool scan = false)
    {
        if (slot.Remaining <= 0)
            return false;

        var installed = CountInstalled(grid, slot, scan);
        if (installed >= slot.Expected || slot.Offer.RemoteRecovery && installed != 0)
            return false;

        if (slot.Offer.RemoteRecovery)
        {
            foreach (var other in site.Slots.Values)
            {
                if (other != slot && other.Offer.Console && CountInstalled(grid, other, scan) < other.Expected)
                    return false;
            }
        }

        if (!TryComp(grid, out ShipRepairDataComponent? repair))
            return true;

        var index = repair.EntityPalette.IndexOf(slot.Offer.Equipment);
        if (index < 0)
            return true;

        foreach (var chunk in repair.Chunks.Values)
        {
            foreach (var spec in chunk.Entities.Values)
            {
                if (spec.ProtoIndex != index || TryGetEntity(spec.OriginalEntity, out var original) && InstalledHere(original.Value, grid))
                    continue;

                if (++installed >= slot.Expected || slot.Offer.RemoteRecovery)
                    return false;
            }
        }

        return true;
    }

    private bool TryFindSlot(EntityUid grid, EntProtoId equipment,
        [NotNullWhen(true)] out StrategicReplacementSiteComponent? site,
        [NotNullWhen(true)] out StrategicReplacementSlot? slot)
    {
        slot = null;
        return TryComp(grid, out site) && site.Slots.TryGetValue(equipment, out slot);
    }

    private void OnUnpackAttempt(Entity<StrategicReplacementBindingComponent> ent, ref FlatpackUnpackAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        string? error = null;
        if (!IsLive(ent))
            error = "strategic-replacement-unavailable";
        else if (!MatchesSite(ent.Comp, args.Grid))
            error = "strategic-replacement-wrong-site";
        else if (Comp<FlatpackComponent>(ent).Entity is not { } equipment ||
                 !TryFindSlot(args.Grid, equipment, out var site, out var slot) || !CanRecover(args.Grid, site, slot, scan: true))
            error = "strategic-replacement-unavailable";

        if (error == null)
            return;

        args.Cancelled = true;
        _popup.PopupEntity(Loc.GetString(error, ("site", ent.Comp.SiteName)), ent.Owner, args.User);
    }

    private void OnUnpacked(Entity<StrategicReplacementBindingComponent> ent, ref FlatpackUnpackedEvent args)
    {
        var binding = EnsureComp<StrategicReplacementBindingComponent>(args.Equipment);
        binding.SiteKey = ent.Comp.SiteKey;
        binding.SiteName = ent.Comp.SiteName;

        if (Comp<FlatpackComponent>(ent).Entity is { } equipment && TryFindSlot(args.Grid, equipment, out _, out var slot))
        {
            slot.Remaining--;
            slot.Equipment.Add(args.Equipment);
        }
    }

    private void OnRepairStore(Entity<StrategicReplacementBindingComponent> ent, ref ShipRepairStoreQueryEvent args) =>
        args.Repairable = false;

    private void OnExamined(Entity<StrategicReplacementBindingComponent> ent, ref ExaminedEvent args) =>
        args.PushMarkup(Loc.GetString("strategic-replacement-bound", ("site", FormattedMessage.EscapeText(ent.Comp.SiteName))));
}
