using Content.Server.NPC.Components;
using Content.Shared._Goobstation.Weapons.SmartGun;
using Content.Shared.Hands.Components; // Mono
using Content.Shared.Wieldable.Components;
using Robust.Server.GameStates;

namespace Content.Server._Goobstation.Weapons.Ranged;

public sealed partial class LaserPointerSystem : SharedLaserPointerSystem
{
    [Dependency] private PvsOverrideSystem _override = default!;

    protected override void PvsOverride(EntityUid entity)
    {
        base.PvsOverride(entity);

        _override.AddGlobalOverride(entity);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var npcCombatQuery = GetEntityQuery<NPCRangedCombatComponent>();
        // Mono Start
        var query = EntityQueryEnumerator<LaserPointerComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var pointer, out var xform))
        {
            if (!pointer.Enabled || Timing.CurTime - pointer.LastNetworkEventTime < pointer.MaxDelayBetweenNetworkEvents ||
                !TryComp<HandsComponent>(xform.ParentUid, out var hands) || hands.ActiveHandEntity != uid ||
                TryComp<WieldableComponent>(uid, out var wieldable) && !wieldable.Wielded ||
                npcCombatQuery.HasComp(xform.ParentUid))
                continue;
            // Mono End

            AddOrRemoveLine(GetNetEntity(uid), pointer, wieldable, xform, null, null);
        }
    }
}
