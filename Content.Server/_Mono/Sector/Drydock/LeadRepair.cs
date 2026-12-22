using Content.Server.Storage.Components;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.AmmoLoader;
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared._Mono.Ships.Components;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private bool IsStoredEquipment(EntityUid uid, EntityPrototype proto)
        => IsArmGun(proto) || HasComp<GasCanisterComponent>(uid) ||
           (HasComp<BallisticAmmoProviderComponent>(uid) || HasComp<CartridgeAmmoComponent>(uid)) && IsArmSpare(proto);

    private void OnRepairSnapshot(Entity<ShipRepairableComponent> ent, ref ShipRepairStoreQueryEvent args)
    {
        if (args.Repairable && HasComp<VesselComponent>(Transform(ent).GridUid) &&
            MetaData(ent).EntityPrototype is { } proto && IsStoredEquipment(ent, proto))
            args.Repairable = false;
    }

    internal bool PrepareRepairedEquipment(EntityUid uid)
    {
        if (!HasComp<VesselComponent>(Transform(uid).GridUid) || MetaData(uid).EntityPrototype is not { } proto)
            return true;
        if (IsStoredEquipment(uid, proto))
            return false;
        if (TryComp<EntityStorageComponent>(uid, out var storage))
            RemoveRepairAmmo(storage.Contents);
        if (TryComp<AmmoLoaderComponent>(uid, out var loader))
            RemoveRepairAmmo(loader.Container);
        if (EngineeringKind(proto) is not { } kind)
            return true;
        var empty = new MachineState { Key = new LoadKey(kind, 0, 0, proto.ID, "0"), Present = true };
        switch (kind)
        {
            case EngineeringAme:
                return ApplyEngineeringJar(uid, null);
            case EngineeringSolid:
                return ApplyEngineeringSolid(uid, empty);
            case EngineeringChemical:
                if (!CaptureEngineeringChemical(uid, empty))
                    return false;
                empty.Reagents.Clear();
                empty.FractionalReagents.Clear();
                return ApplyEngineeringChemical(uid, empty);
            case EngineeringReactor:
                var reactor = Comp<NuclearReactorComponent>(uid);
                empty.Width = reactor.ReactorGridWidth;
                empty.Height = reactor.ReactorGridHeight;
                empty.Temperature = reactor.Temperature;
                empty.Insertion = reactor.ControlRodInsertion;
                for (var x = 0; x < empty.Width; x++)
                for (var y = 0; y < empty.Height; y++)
                    empty.Cells.Add(new CellState(x, y, null));
                return ApplyEngineeringReactor(uid, empty);
            default:
                return true;
        }
    }

    private void RemoveRepairAmmo(BaseContainer container)
    {
        var items = container.ContainedEntities;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (MetaData(items[i]).EntityPrototype is { } proto && IsArmSpare(proto))
                Del(items[i]);
        }
    }
}
