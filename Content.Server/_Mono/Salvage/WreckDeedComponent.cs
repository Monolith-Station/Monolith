namespace Content.Server._Mono.Salvage;

[RegisterComponent]
public sealed partial class WreckDeedComponent : Component
{
    /// <summary>
    /// The original wreck, even if the console or crate moves to another grid.
    /// </summary>
    [DataField] public EntityUid Grid;

    /// <summary>
    /// The crate only offers the deed once this console is gone.
    /// </summary>
    [DataField] public EntityUid? Console;
}
