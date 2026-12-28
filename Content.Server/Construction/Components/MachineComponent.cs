using Content.Shared.Construction.Components;
using Content.Shared.Construction.Prototypes; // Mono
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server.Construction.Components;

[RegisterComponent]
public sealed partial class MachineComponent : Component
{
    [DataField]
    public EntProtoId<MachineBoardComponent>? Board { get; private set; }

    [ViewVariables]
    public Container BoardContainer = default!;
    [ViewVariables]
    public Container PartContainer = default!;

    /// <summary>
    /// Mono - override of parts to initally spawn. Can be used to stock a machine with non-default parts.
    /// </summary
    [DataField]
    public Dictionary<ProtoId<MachinePartPrototype>, EntProtoId> PartOverrides = new();

    /// <summary>
    /// Mono - Installed replacements by part type, consumed when a saved POI rebuilds its machine.
    /// </summary>
    [DataField]
    public Dictionary<string, List<string>>? RestoredParts;
}

// Frontier: maintain upgradeable machine parts
/// <summary>
/// The different types of scaling that are available for machine upgrades
/// </summary>
public enum MachineUpgradeScalingType : byte
{
    Linear,
    Exponential
}
// End Frontier
