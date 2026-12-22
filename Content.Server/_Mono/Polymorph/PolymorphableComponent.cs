namespace Content.Server.Polymorph.Components;

public sealed partial class PolymorphableComponent
{
    /// <summary>
    /// Actions built at runtime, separate from prototype IDs.
    /// </summary>
    public Dictionary<string, EntityUid>? ConfiguredActions;
}

public sealed partial class PolymorphedEntityComponent
{
    /// <summary>
    /// Prevents the form's queued deletion from reverting it a second time.
    /// </summary>
    public bool Reverted;
}
