using Content.Shared._White.Standing;

namespace Content.Shared._Mono.Traits.Physical;

public sealed class MobilityTrainingTraitSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<LayingDownModifierComponent, ComponentStartup>(OnStartup);
    }

    private void OnStartup(Entity<LayingDownModifierComponent> ent, ref ComponentStartup args)
    {
        if (!TryComp<LayingDownComponent>(ent, out var laying))
            return;

        laying.StandingUpTime *= ent.Comp.StandUpMultiplier;
        laying.SpeedModify *= ent.Comp.SpeedModMultiplier;

    }
}
