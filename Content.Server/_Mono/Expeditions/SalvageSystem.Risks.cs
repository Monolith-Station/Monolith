using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.Defusable.Components;
using Content.Server.Explosion.EntitySystems;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Salvage.Expeditions;
using Robust.Shared.Containers;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Server.Salvage;

internal sealed class DistrictContract(Vector2i tile, DistrictRisk risks, int reward)
{
    public Vector2i Tile = tile;
    public DistrictRisk Risks = risks;
    public int Reward = reward;
    public byte Count => (byte) BitOperations.PopCount((uint) Risks);
    public bool Started;
    public bool Vented;
    public TimeSpan NextSignal;
    public DistrictRelief? Response;
}

public sealed partial class SalvageSystem
{
    private HashSet<Entity<ActorComponent>> _nearContract = new();

    private DistrictContract RollContract(SharedDistrictDunGen settings, DistrictOrders order, Vector2i tile)
    {
        var config = settings.Risks;
        var count = _random.Pick(config.Counts);
        var pool = new List<DistrictRisk>(config.Bonuses.Keys);
        _random.Shuffle(pool);
        DistrictRisk selected = 0;
        var percent = 100;
        foreach (var risk in pool)
        {
            if (count == 0)
                break;
            var incompatible = risk switch
            {
                DistrictRisk.HotCargo => !IsManifestOrder(order),
                DistrictRisk.Counterattack or DistrictRisk.DeadMansSwitch => order is DistrictOrders.Disarm or DistrictOrders.Jammer,
                DistrictRisk.Reinforced or DistrictRisk.EliteDetail => (selected & (DistrictRisk.Reinforced | DistrictRisk.EliteDetail)) != 0,
                _ => false,
            };
            if (incompatible)
                continue;

            selected |= risk;
            percent += config.Bonuses[risk];
            count--;
        }

        var reward = (int) ((long) settings.ContractRewards[order] * percent / 100);
        return new DistrictContract(tile, selected, reward);
    }

    private void OnManifestTaken(EntityUid uid, DistrictManifestComponent proof, EntGotInsertedIntoContainerMessage args)
    {
        if (proof.Original != uid || proof.Reward <= 0 || _district is not { } map ||
            !TryComp<SharedDistrictComponent>(map, out var district) || district.Deadline <= _timing.CurTime ||
            !district.Objectives.TryGetValue(proof.Order, out var item) || item != uid || !InDistrict(Transform(uid).MapUid, map))
            return;
        StartContractRisks(district, proof.Order);
    }

    private void StartContractRisks(SharedDistrictComponent district, DistrictOrders order)
    {
        if (_district is not { } map || !district.Contracts.TryGetValue(order, out var contract) || contract.Started ||
            !TryComp<MapGridComponent>(map, out var grid))
            return;

        contract.Started = true;
        if ((contract.Risks & DistrictRisk.Counterattack) != 0)
            contract.Response = new DistrictRelief(_timing.CurTime);
        if ((contract.Risks & DistrictRisk.DeadMansSwitch) != 0)
        {
            var charge = SpawnAtPosition(district.Settings.Risks.Charge, _mapSystem.GridTileToLocal(map, grid, contract.Tile));
            if (TryComp<DefusableComponent>(charge, out var bomb))
                _defusable.TryStartCountdown(charge, null, bomb);
        }
    }

    private void UpdateContractRisks(EntityUid map, SharedDistrictComponent district, DistrictOrders order, EntityUid item, TimeSpan now)
    {
        var contract = district.Contracts[order];
        if (contract.Risks == 0)
            return;

        var config = district.Settings.Risks;
        if (!contract.Started && IsManifestOrder(order) && (Transform(item).GridUid != map ||
            _transform.GetGridOrMapTilePosition(item) != contract.Tile))
            StartContractRisks(district, order);

        if ((contract.Risks & DistrictRisk.Contaminated) != 0 && !contract.Vented && TryComp<MapGridComponent>(map, out var grid))
        {
            var site = _mapSystem.GridTileToLocal(map, grid, contract.Tile);
            _nearContract.Clear();
            EntityManager.System<EntityLookupSystem>().GetEntitiesInRange(site, config.GasRange, _nearContract, LookupFlags.Dynamic);
            foreach (var (actor, _) in _nearContract)
            {
                if (!_mobState.IsAlive(actor) || Transform(actor).GridUid != map)
                    continue;
                contract.Vented = true;
                EntityManager.System<TriggerSystem>().Trigger(SpawnAtPosition(config.Gas, site));
                break;
            }
        }

        if ((contract.Risks & DistrictRisk.HotCargo) == 0 || !contract.Started || now < contract.NextSignal)
            return;
        contract.NextSignal = now + config.SignalInterval;
        if (district.Chart.Sector(_transform.GetWorldPosition(item)) is { } sector)
            Announce(map, Loc.GetString("expedition-contract-signal", ("sector", sector)));
    }
}
