using Content.Server.Power.EntitySystems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Stacks;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server.Salvage;

[RegisterComponent]
public sealed partial class DistrictManifestComponent : Component
{
    public EntityUid Original;
    public int Reward;
}

public sealed partial class SalvageSystem
{
    [Dependency] private SharedHandsSystem _districtHands = default!;
    [Dependency] private SharedStackSystem _districtStacks = default!;

    private void IssueOrder(EntityUid map, SharedDistrictComponent district, DistrictOrders order,
        Vector2i tile, EntProtoId prototype)
    {
        var item = SpawnAtPosition(prototype, _mapSystem.GridTileToLocal(map, Comp<MapGridComponent>(map), tile));
        var manifest = EnsureComp<DistrictManifestComponent>(item);
        manifest.Original = item;
        manifest.Reward = district.Settings.ContractReward;
        district.Manifests.Add(order, item);
        district.Orders |= order;
    }

    private void UpdateOrders(EntityUid map, SharedDistrictComponent district)
    {
        var previous = district.Orders;
        if (district.FreightDesk is { } desk && _timing.CurTime >= district.FreightDue)
        {
            district.FreightDesk = null;
            IssueOrder(map, district, DistrictOrders.Freight, desk, district.Settings.FreightManifest);
            Announce(map, Loc.GetString("expedition-district-freight-arrived"));
        }

        foreach (var (order, item) in district.Manifests)
        {
            if (!TerminatingOrDeleted(item) && !EntityManager.IsQueuedForDeletion(item) &&
                Transform(item).MapID != _gameTicker.DefaultMap)
                continue;

            district.Orders &= ~order;
            district.Manifests.Remove(order);
        }

        if (previous != district.Orders)
            RefreshDistrictConsoles();
    }

    private void OnDeliverManifest(EntityUid uid, SalvageExpeditionConsoleComponent console, InteractUsingEvent args)
    {
        if (args.Handled || !TryComp<DistrictManifestComponent>(args.Used, out var proof) ||
            proof.Original != args.Used || proof.Reward <= 0 || EntityManager.IsQueuedForDeletion(args.Used) ||
            _districtHands.GetActiveItem(args.User) != args.Used)
            return;

        args.Handled = true;
        if (Transform(uid).MapID != _gameTicker.DefaultMap || Transform(args.Used).MapID != _gameTicker.DefaultMap)
        {
            _popupSystem.PopupEntity(Loc.GetString("expedition-district-extract-first"), uid, args.User);
            return;
        }

        if (!this.IsPowered(uid, EntityManager))
            return;

        var reward = proof.Reward;
        proof.Reward = 0;
        var cash = SpawnAtPosition("SpaceCash", Transform(args.User).Coordinates);
        if (_districtStacks.GetMaxCount(cash) < reward)
        {
            QueueDel(cash);
            proof.Reward = reward;
            Log.Error($"District reward {reward} exceeds cash stack limit");
            return;
        }

        _districtStacks.SetCount(cash, reward);
        QueueDel(args.Used);
        _districtHands.TryPickupAnyHand(args.User, cash);
        _popupSystem.PopupEntity(Loc.GetString("expedition-district-paid", ("reward", reward)), uid, args.User);
    }
}
