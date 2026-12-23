using Content.Shared.Weapons.Ranged.Components;

namespace Content.Server.Weapons.Ranged.Systems;

public sealed partial class GunSystem
{
    internal bool TryResetDrydockAmmo(Entity<BallisticAmmoProviderComponent> ent, int virtualCount)
    {
        if (!Containers.TryGetContainer(ent.Owner, ent.Comp.Container.ID, out var container) ||
            container != ent.Comp.Container)
            return false;

        var contents = container.ContainedEntities;
        for (var i = contents.Count - 1; i >= 0; i--)
        {
            Del(contents[i]);
            if (contents.Count != i)
                return false;
        }

        if (ent.Comp.Entities.Count > 0)
        {
            ent.Comp.Entities.Clear();
            DirtyField(ent.Owner, ent.Comp, nameof(BallisticAmmoProviderComponent.Entities));
        }
        SetBallisticUnspawned(ent, virtualCount);
        return true;
    }
}
