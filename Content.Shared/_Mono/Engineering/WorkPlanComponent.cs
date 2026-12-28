using Content.Shared.Atmos.Components;
using Content.Shared.DoAfter;
using Content.Shared.RCD;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Engineering;

[RegisterComponent, NetworkedComponent]
public sealed partial class WorkPlannerComponent : Component
{
    [DataField(required: true)] public SoundSpecifier ModeSound = default!;
    [DataField(required: true)] public SoundSpecifier AnchorSound = default!;
    [DataField(required: true)] public SoundSpecifier ConfirmSound = default!;
    [DataField(required: true)] public SoundSpecifier StartSound = default!;
    [DataField(required: true)] public int MaxTiles;
    [DataField(required: true)] public int MaxPlans;
    [DataField(required: true)] public float PlanRange;
    [DataField] public ProtoId<RCDPrototype>? Straight;
    [DataField] public ProtoId<RCDPrototype>? Bend;
    [DataField] public EntProtoId? Seal;
    [DataField] public int SealCost;
    [DataField] public float SealTime;
}

[Serializable, NetSerializable]
public enum WorkPattern : byte
{
    Line,
    Perimeter,
    Fill,
    HorizontalFirst,
    VerticalFirst,
    Seal,
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class WorkPlanComponent : Component
{
    public override bool SendOnlyToOwner => true;
    [AutoNetworkedField] public EntityUid Tool;
    [AutoNetworkedField] public EntityUid? Grid;
    [AutoNetworkedField] public WorkPattern Pattern;
    [AutoNetworkedField] public List<Vector2i> Tiles = new();
    [AutoNetworkedField] public int Index;
    [AutoNetworkedField] public ulong Completed;
    /// <summary>Tiles covered by existing construction or an earlier batch when the cost was quoted.</summary>
    [AutoNetworkedField] public ulong Covered;
    public bool StepSucceeded;
    public bool IsComplete(int index) => (Completed & (1UL << index)) != 0;
    public bool Finished => Completed == (ulong.MaxValue >> (64 - Tiles.Count));
    [AutoNetworkedField] public bool Executing;
    public bool Dispatch;
    public int Cost;
    public ProtoId<RCDPrototype>? RestoreRecipe;
    public Direction RestoreDirection;
    public AtmosPipeLayer? RestoreLayer;
    [AutoNetworkedField] public bool Ready;
    public bool Blocked;
    public TimeSpan NextCheck;
    public DoAfterId? Job;
    [AutoNetworkedField] public ProtoId<RCDPrototype>? Recipe;
    [AutoNetworkedField] public Direction Direction;
    [AutoNetworkedField] public AtmosPipeLayer? Layer;
    public uint Revision;

    public WorkBatch Snapshot() => new(Tiles, Pattern, Recipe, Direction, Layer, Revision, Cost, Covered);

    public void Load(WorkBatch batch)
    {
        Tiles = batch.Tiles;
        Pattern = batch.Pattern;
        Recipe = batch.Recipe;
        Direction = batch.Direction;
        Layer = batch.Layer;
        Revision = batch.Revision;
        Cost = batch.Cost;
        Covered = batch.Covered;
        Index = 0;
        Completed = 0;
        Ready = true;
        Blocked = false;
    }
}

[Serializable, NetSerializable]
public sealed record WorkBatch(List<Vector2i> Tiles, WorkPattern Pattern, ProtoId<RCDPrototype>? Recipe,
    Direction Direction, AtmosPipeLayer? Layer, uint Revision, int Cost, ulong Covered);

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class WorkQueueComponent : Component
{
    public override bool SendOnlyToOwner => true;
    [AutoNetworkedField] public List<WorkBatch> Batches = new();
}
