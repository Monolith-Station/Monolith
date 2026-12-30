namespace Content.Server._NF.PublicTransit.Components;

[RegisterComponent, UnsavedComponent, Access(typeof(PublicTransitSystem))]
public sealed partial class StationTransitOverrideComponent : Component
{
    public bool? Enabled;
}
