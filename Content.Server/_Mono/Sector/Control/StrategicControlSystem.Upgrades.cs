using System.Linq;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Database;

namespace Content.Server._Mono.Sector.Control;

public sealed partial class StrategicControlSystem
{
    private int? Capacity(EntityUid grid, string kind)
    {
        if (kind == "materials")
            return CompOrNull<StrategicMaterialStorageComponent>(grid)?.MaxUnits;
        if (!TryComp<DrydockComponent>(grid, out var dock))
            return null;
        return kind switch
        {
            "berths" => dock.MaxStoredHulls,
            "personal" when dock.AllowPersonalStorage => dock.MaxPersonalHulls,
            "company" => dock.MaxCompanyGuns,
            "equipment" when dock.AllowPersonalStorage => dock.MaxPersonalGuns,
            _ => null,
        };
    }

    private void SetCapacity(EntityUid grid, string kind, int capacity)
    {
        if (kind == "materials")
        {
            var storage = Comp<StrategicMaterialStorageComponent>(grid);
            storage.MaxUnits = capacity;
            Dirty(grid, storage);
            return;
        }
        var dock = Comp<DrydockComponent>(grid);
        switch (kind)
        {
            case "berths": dock.MaxStoredHulls = capacity; break;
            case "personal": dock.MaxPersonalHulls = capacity; break;
            case "company": dock.MaxCompanyGuns = capacity; break;
            case "equipment": dock.MaxPersonalGuns = capacity; break;
        }
    }

    private bool FitsCapacity(EntityUid grid, string kind, int limit)
    {
        if (kind == "materials")
            return Comp<StrategicMaterialStorageComponent>(grid).Materials.Values.Sum(count => (long) count) <= limit;
        var dock = Comp<DrydockComponent>(grid);
        return kind switch
        {
            "berths" => dock.StoredHulls.Count(h => !h.Personal) <= limit,
            "personal" => dock.StoredHulls.Where(h => h.Personal)
                .GroupBy(h => h.OwnerCkey, StringComparer.OrdinalIgnoreCase).All(group => group.Count() <= limit),
            "company" => Fits(dock.CompanyGuns),
            "equipment" => dock.PersonalGuns.Values.All(Fits),
            _ => false,
        };

        bool Fits(Dictionary<string, int> counts) => _drydock.GetRack(counts) is { } rack &&
            rack.Guns.Count <= limit && rack.SupplyCount <= limit;
    }

    internal void RestoreUpgrades(EntityUid grid, StrategicOutpostComponent site, Dictionary<string, int> saved)
    {
        foreach (var (kind, level) in saved)
        {
            if (level <= 0 || !MountRules.Upgrades.TryGetValue(kind, out var rule) ||
                Capacity(grid, kind) is not { } capacity || (long) level * rule.Step > int.MaxValue - capacity ||
                (long) level * rule.Points > int.MaxValue || !site.StationUpgrades.TryAdd(kind, level))
                continue;
            SetCapacity(grid, kind, capacity + level * rule.Step);
        }
    }

    private void SurveyUpgrades(EntityUid grid, StrategicOutpostComponent site, StrategicMountLayout layout)
    {
        foreach (var (kind, rule) in MountRules.Upgrades)
        {
            if (Capacity(grid, kind) is not { } capacity)
                continue;
            var level = site.StationUpgrades.GetValueOrDefault(kind);
            layout.Used += level * rule.Points;
            layout.Upgrades.Add(new(kind, level, capacity, rule.Step, rule.Price, rule.Points, rule.Seconds,
                level > 0 && FitsCapacity(grid, kind, capacity - rule.Step)));
        }
    }

    internal string? ChangeUpgrade(EntityUid grid, StrategicOutpostComponent site, EntityUid actor,
        StrategicMountLayout layout, int index, bool remove)
    {
        if ((uint) index >= layout.Upgrades.Count)
            return "strategic-mount-stale";
        var offer = layout.Upgrades[index];
        var kind = offer.Kind;
        if (offer.Level != site.StationUpgrades.GetValueOrDefault(kind) || Capacity(grid, kind) != offer.Capacity)
            return "strategic-mount-stale";
        if (remove)
        {
            if (offer.Level <= 0 || !FitsCapacity(grid, kind, offer.Capacity - offer.Step))
                return "strategic-upgrade-in-use";
        }
        else
        {
            if (_depot.ControlSeconds(site) < offer.RequiredSeconds)
                return "strategic-machine-time";
            if (offer.Points > layout.Capacity - layout.Used || offer.Step > int.MaxValue - offer.Capacity)
                return "strategic-mount-budget";
            if (offer.Price > site.Balance)
                return "strategic-control-insufficient";
            site.Balance -= offer.Price;
            Dirty(grid, site);
        }
        var delta = remove ? -1 : 1;
        var level = offer.Level + delta;
        if (level == 0)
            site.StationUpgrades.Remove(kind);
        else
            site.StationUpgrades[kind] = level;
        var capacity = offer.Capacity + delta * offer.Step;
        SetCapacity(grid, kind, capacity);
        layout.Used += delta * offer.Points;
        layout.Upgrades[index] = offer with { Level = level, Capacity = capacity,
            CanRemove = level > 0 && FitsCapacity(grid, kind, capacity - offer.Step) };
        _audit.Add(LogType.Action, $"{ToPrettyString(actor)} changed {kind} on {ToPrettyString(grid)} to tier {level} for {(remove ? 0 : offer.Price)}.");
        return null;
    }
}
