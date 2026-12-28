using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Storage;

namespace Content.Server.Chemistry.EntitySystems;

public sealed partial class ChemMasterSystem
{
    private bool TryReservePills(Entity<StorageComponent> container, EntityUid user, FixedPoint2 dosage,
        (EntityUid Item, Entity<SolutionComponent> Solution)[] pills)
    {
        for (var i = 0; i < pills.Length; i++)
        {
            var item = Spawn(PillPrototypeId);
            if (_solutionContainerSystem.TryGetSolution(item, SharedChemMaster.PillSolutionName, out var solution, out var contents) &&
                contents.Volume == 0 && contents.AvailableVolume >= dosage &&
                _storageSystem.Insert(container, item, out _, user, container.Comp, playSound: i == pills.Length - 1) &&
                container.Comp.Container.Contains(item) && !EntityManager.IsQueuedForDeletion(item))
            {
                pills[i] = (item, solution.Value);
                continue;
            }

            Del(item);
            for (var j = 0; j < i; j++)
                Del(pills[j].Item);
            return false;
        }

        return true;
    }

    private string GetCanisterLabel(StorageComponent storage)
    {
        string? common = null;
        foreach (var item in storage.Container.ContainedEntities)
        {
            if (!_solutionContainerSystem.TryGetSolution(item, SharedChemMaster.PillSolutionName, out _, out var solution))
                return string.Empty;

            var label = SharedChemMaster.GenerateLabel(solution.Contents, ProtoMan);
            if (common != null && common != label)
                return string.Empty;
            common = label;
        }

        return common ?? string.Empty;
    }
}
