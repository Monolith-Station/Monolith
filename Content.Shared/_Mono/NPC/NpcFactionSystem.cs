using Content.Shared.NPC.Components;

namespace Content.Shared.NPC.Systems;

public sealed partial class NpcFactionSystem
{
    public void UnignoreEntity(Entity<FactionExceptionComponent?> ent, EntityUid target)
    {
        if (!Resolve(ent, ref ent.Comp, false) || !ent.Comp.Ignored.Remove(target) || ent.Comp.Hostiles.Contains(target))
            return;

        if (_trackerQuery.TryGetComponent(target, out var tracker))
            tracker.Entities.Remove(ent);
    }
}
