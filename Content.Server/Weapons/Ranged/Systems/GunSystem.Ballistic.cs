using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Map;

namespace Content.Server.Weapons.Ranged.Systems;

public sealed partial class GunSystem
{
    /// <summary>
    /// Adds an ammo entity to a BallisticAmmoProvider (Mono - entire method)
    /// </summary>
    public void AddBallisticAmmo(Entity<BallisticAmmoProviderComponent?> ent, EntityUid ammoEntity, bool restore = false)
    {
        if (!Resolve(ent, ref ent.Comp))
            return;
        if (restore && ent.Comp.FireInLoadOrder)
            ent.Comp.Entities.Insert(0, ammoEntity);
        else
            ent.Comp.Entities.Add(ammoEntity);
        DirtyField(ent, ent.Comp, nameof(BallisticAmmoProviderComponent.Entities));
    }

    protected override void Cycle(EntityUid uid, BallisticAmmoProviderComponent component, MapCoordinates coordinates)
    {
        EntityUid? ent = null;

        // TODO: Combine with TakeAmmo
        if (component.Entities.Count > 0)
        {
            var index = component.FireInLoadOrder ? 0 : component.Entities.Count - 1;
            var existing = component.Entities[index];
            component.Entities.RemoveAt(index);
            DirtyField(uid, component, nameof(BallisticAmmoProviderComponent.Entities));

            Containers.Remove(existing, component.Container);
			ent = existing; //Mono: Sound bugfix
            EnsureShootable(existing);
        }
        else if (component.UnspawnedCount > 0 && !component.InfiniteUnspawned) // Mono - no ammo generator
        {
            component.UnspawnedCount--;
            DirtyField(uid, component, nameof(BallisticAmmoProviderComponent.UnspawnedCount));
            ent = Spawn(component.Proto, coordinates);
            EnsureShootable(ent.Value);
        }

        if (ent != null)
            EjectCartridge(ent.Value);

        var cycledEvent = new GunCycledEvent();
        RaiseLocalEvent(uid, ref cycledEvent);
    }
}
