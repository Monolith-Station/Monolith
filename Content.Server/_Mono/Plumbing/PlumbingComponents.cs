using System.Numerics;
using Content.Shared._Mono.Plumbing;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._Mono.Plumbing;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class PlumbingDeviceComponent : Component
{
    [DataField]
    public TimeSpan UpdateInterval = TimeSpan.FromSeconds(2);

    [DataField]
    public FixedPoint2 TransferAmount = 20;

    [DataField]
    public SoundSpecifier? ClickSound;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextUpdate;

    public int ScheduleIndex = -1;
}

[RegisterComponent]
public sealed partial class PlumbingInletComponent : Component
{
    [DataField(required: true)]
    public string SolutionName = default!;

    [DataField]
    public string[] InletNames = ["inlet"];

    public int NextInlet;
}

[RegisterComponent]
public sealed partial class PlumbingOutletComponent : Component
{
    [DataField]
    public string SolutionName = "output";

    /// <summary>When set, use the inserted item's FitsInDispenser solution instead of a machine buffer.</summary>
    [DataField]
    public string? ContainerSlotId;

    [DataField]
    public bool Enabled = true;
}

[RegisterComponent]
public sealed partial class PlungeableComponent : Component
{
    [DataField(required: true)]
    public SoundSpecifier DrainSound = default!;
}

[RegisterComponent]
public sealed partial class PlumbingFilterComponent : Component
{
    [DataField]
    public string FilterNodeName = "outletFilter";

    [DataField]
    public int MaxReagents;

    [DataField]
    public bool Enabled = true;

    [DataField]
    public HashSet<string> FilteredReagents = new();
}

[RegisterComponent]
public sealed partial class PlumbingReactorComponent : Component
{
    [DataField]
    public string InletName = "inlet";

    [DataField]
    public string BufferSolutionName = "buffer";

    [DataField]
    public string OutputSolutionName = "output";

    [DataField]
    public int MaxTargets;

    [DataField]
    public bool Enabled = true;

    [DataField]
    public Dictionary<string, FixedPoint2> ReagentTargets = new();

    /// <summary>Exact quantities before the reaction, retained until all products have drained.</summary>
    [DataField]
    public List<ReagentQuantity> ReactionInputs = new();

    [DataField]
    public float TargetTemperature = Shared.Atmos.Atmospherics.T20C;

    [DataField]
    public float MaxTemperature;

    [DataField]
    public float HeatTransferPower;

    [DataField]
    public float TemperatureTolerance;

    [DataField]
    public int OutputLimit;

    public bool Stalled;
    public bool OutputBlocked;
}

[RegisterComponent]
public sealed partial class PlumbingPillPressComponent : Component
{
    [DataField]
    public string BufferSolutionName = "buffer";

    [DataField]
    public string StagingEastSolutionName = "stagingEast";

    [DataField]
    public string StagingWestSolutionName = "stagingWest";

    [DataField]
    public string InletEastNodeName = "mixingInletEast";

    [DataField]
    public string InletWestNodeName = "mixingInletWest";

    [DataField(required: true)]
    public EntProtoId Pill;

    [DataField(required: true)]
    public EntProtoId Patch;

    [DataField]
    public Vector2 OutputOffset;

    [DataField]
    public int OutputLimit;

    [DataField]
    public uint Dosage;

    [DataField]
    public PillPressOutputMode OutputMode;

    [DataField]
    public uint PillType;

    [DataField]
    public bool Enabled = true;

    [DataField]
    public bool MixingEnabled;

    [DataField]
    public float InletRatioEast;
}

[RegisterComponent]
public sealed partial class PlumbingSynthesizerComponent : Component
{
    [DataField]
    public string BufferSolutionName = "buffer";

    [DataField]
    public Dictionary<ProtoId<ReagentPrototype>, float> GeneratableReagents = new();

    [DataField]
    public ProtoId<ReagentPrototype>? SelectedReagent;

    [DataField]
    public bool Enabled = true;

    [DataField]
    public float ChargeRate;

    public int DisplayCharge = -1;
}

[RegisterComponent]
public sealed partial class PlumbingSmartDispenserComponent : Component
{
    [DataField]
    public string SolutionName = "fridge";

    [DataField]
    public FixedPoint2 MaxPerReagent;

    internal Dictionary<EntityUid, PlumbingContainerBinding> HeldContainers = new();
}

internal sealed class PlumbingContainerBinding(EntityUid item, EntityUid solution, uint id)
{
    public EntityUid Item = item;
    public EntityUid Solution = solution;
    public uint Id = id;
    public uint Revision;
    public ContainerInfo? Snapshot;
}

[RegisterComponent]
public sealed partial class PlumbingBoundContainerComponent : Component
{
    public HashSet<(EntityUid Dispenser, EntityUid Actor)> Viewers = new();
}
