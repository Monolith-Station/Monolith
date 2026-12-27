namespace Content.Server.Lathe.Components;

/// <summary>
/// For EntityQuery to keep track of which lathes are producing
/// </summary>
[RegisterComponent]
public sealed partial class LatheProducingComponent : Component
{
    /// <summary>
    /// The time at which production began
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public TimeSpan StartTime;

    public TimeSpan? PowerLostAt; // Mono

    /// <summary>
    /// How long it takes to produce the recipe.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public TimeSpan ProductionLength;

    /// <summary>
    /// The Entity that queued this recipe - Mono
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public EntityUid? Actor;

    /// <summary>
    /// Mono - How much materials will we make and consume.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public int BulkMaterialPrintMultiplier;
}

