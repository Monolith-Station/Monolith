using System.Numerics;
using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.ShipRepair;

/// <summary>
/// Raised to check if entity should be included in repair data.
/// </summary>
[ByRefEvent]
public record struct ShipRepairStoreQueryEvent(bool Repairable = true);

/// <summary>
/// Raised to check on the original of an entity we're trying to reinstate, if such an original still exists.
/// </summary>
[ByRefEvent]
public record struct ShipRepairReinstateQueryEvent(bool Repairable = true, bool Handled = false);

[Serializable, NetSerializable]
public record struct ShipRepairTarget(int Id, int ProtoIndex, NetEntity? Original, int Cost);

[Serializable, NetSerializable]
public sealed partial class ShipRepairDoAfterEvent : DoAfterEvent
{
    public NetEntity TargetGrid;
    public uint Revision;
    public Vector2i TargetGridIndices;
    public Vector2 LocalClick;
    public int CurrentTile;
    public int StoredTile;
    public int Cost;
    public List<ShipRepairTarget>? Targets;

    public override DoAfterEvent Clone() => new ShipRepairDoAfterEvent
    {
        TargetGrid = TargetGrid,
        Revision = Revision,
        TargetGridIndices = TargetGridIndices,
        LocalClick = LocalClick,
        CurrentTile = CurrentTile,
        StoredTile = StoredTile,
        Cost = Cost,
        Targets = Targets == null ? null : new(Targets),
    };

    public override bool IsDuplicate(DoAfterEvent other)
    {
        if (other is not ShipRepairDoAfterEvent repair || TargetGrid != repair.TargetGrid
            || Revision != repair.Revision || TargetGridIndices != repair.TargetGridIndices)
            return false;

        if (Targets == null || repair.Targets == null)
            return Targets == null && repair.Targets == null;

        foreach (var target in Targets)
        {
            foreach (var pending in repair.Targets)
            {
                if (target.Id == pending.Id)
                    return true;
            }
        }

        return false;
    }
}
