using System.Numerics;
using Content.Shared._Mono.Company;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.Datums;

[Serializable, NetSerializable]
public sealed class RequestSectorMapMessage : EntityEventArgs;

[Serializable, NetSerializable]
public sealed class SectorMapStateMessage : EntityEventArgs
{
    public List<SectorMapOutpostDto> Outposts = new();
}

[Serializable, NetSerializable]
public struct SectorMapOutpostDto
{
    public NetEntity Grid;
    public string Name;
    public int SectorRadius;
    public bool Capturable;
    public SectorControl Control;
    public ProtoId<CompanyPrototype>? Owner;
    public int Fuel;
    public int Munitions;
    public int Parts;
    public Vector2 WorldPos;
}
