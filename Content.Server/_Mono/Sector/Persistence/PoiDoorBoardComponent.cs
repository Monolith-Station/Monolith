using Content.Shared.Access;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Persistence;

[RegisterComponent]
public sealed partial class PoiDoorBoardComponent : Component
{
    /// <summary>
    /// The installed door electronics. Null records an empty slot, unlike an old save with no board data.
    /// </summary>
    [DataField]
    public EntProtoId? Board;

    /// <summary>
    /// Access groups programmed on the board, including an empty list for public doors.
    /// </summary>
    [DataField]
    public List<HashSet<ProtoId<AccessLevelPrototype>>> Access = new();

    /// <summary>
    /// Access tags the board explicitly rejects.
    /// </summary>
    [DataField]
    public HashSet<ProtoId<AccessLevelPrototype>> DenyTags = new();

    /// <summary>
    /// Whether the installed reader checks access.
    /// </summary>
    [DataField]
    public bool Enabled = true;
}
