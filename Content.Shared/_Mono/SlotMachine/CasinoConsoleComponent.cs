using Content.Shared._Mono.Sector.Components;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.SlotMachine;

[RegisterComponent]
public sealed partial class CasinoConsoleComponent : Component
{
    [DataField(required: true)]
    public EntProtoId Cabinet;

    public Guid Revision;
    public EntityUid? Operator;
    public ICommonSession? Session;
    public EntityCoordinates Position;
    public EntityUid Grid;
    public StrategicOutpostComponent? Site;
    public uint ControlRevision;
    public string? Company;
    public string? Outpost;
    public ulong HouseRevision;
    public ulong PolicyRevision;
    public int Treasury;
    public int Page;
    public TimeSpan NextRefresh;
    public List<(EntityUid Uid, uint Revision, Vector2i Tile, byte Mask, bool Busy)> Cabinets = [];
}
