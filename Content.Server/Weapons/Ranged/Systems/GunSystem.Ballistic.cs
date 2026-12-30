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
            // Mono Start
            if (TryTakeBallisticRound((uid, component), true, out var existing))
            {
                ent = existing; //Mono: Sound bugfix
                EnsureShootable(existing);
            }
            // Mono End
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
