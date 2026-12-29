using Content.Server.Gatherable;
using Content.Server.Gatherable.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Content.Shared.Weapons.Hitscan.Systems;

namespace Content.Server._Mono.Gatherable;

public sealed partial class GatherableSystemHitscan : EntitySystem
{
    [Dependency] private GatherableSystem _gather = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<HitscanGatheringComponent, HitscanRaycastFiredEvent>(OnRaycast, before: [typeof(HitscanBasicDamageSystem)]);
        SubscribeLocalEvent<HitscanGatheringComponent, HitscanDamageDealtEvent>(OnHitscanHit);
    }

    private void OnRaycast(Entity<HitscanGatheringComponent> ent, ref HitscanRaycastFiredEvent ev)
    {
        ent.Comp.Weapon = ev.Gun;
    }

    private void OnHitscanHit(Entity<HitscanGatheringComponent> ent, ref HitscanDamageDealtEvent ev)
    {
        if (!TryComp<GatherableComponent>(ev.Target, out var gatherable) || gatherable.Gathered)
            return;

        _gather.MineRock(ev.Target, ent, gatherable);
    }
}
