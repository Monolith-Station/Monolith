namespace Content.Shared._Mono.Audio;

[RegisterComponent, UnsavedComponent]
public sealed partial class GridCollisionSoundBudgetComponent : Component
{
    /// <summary>
    /// End of the current shared collision sound window.
    /// </summary>
    [ViewVariables]
    public TimeSpan ResetAt;

    /// <summary>
    /// Number of collision sounds allowed through this window.
    /// </summary>
    [ViewVariables]
    public int Used;
}
