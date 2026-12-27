namespace Content.Server._Mono.Detection;

/// <summary>
/// Makes a grid completely undetectable outside of a given range.
/// </summary>
[RegisterComponent]
public sealed partial class MaximumVisualRangeComponent : Component
{
    [DataField]
    public int Range = 8192;
}