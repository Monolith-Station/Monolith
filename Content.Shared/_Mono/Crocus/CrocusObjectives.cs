using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Crocus;

[RegisterComponent, NetworkedComponent, UnsavedComponent]
public sealed partial class CrocusObjectivesComponent : Component
{
    public override bool SendOnlyToOwner => true;
}

[Serializable, NetSerializable]
public sealed class CrocusWatchObjectives(NetEntity viewer, bool open) : EntityEventArgs
{
    public NetEntity Viewer = viewer;
    public bool Open = open;
}

[Serializable, NetSerializable]
public enum CrocusMission : byte
{
    Radio,
    Occupation,
    Nanites,
    Blackout,
    Demolition,
}

[Serializable, NetSerializable]
public enum CrocusControl : byte
{
    Neutral,
    Contested,
    Tsf,
    Pdv,
}

[Serializable, NetSerializable]
public record struct CrocusOrders(CrocusMission Mission, TimeSpan HoldInterval, float Radius, int ShipmentSize,
    TimeSpan Fuse, int DemolitionPoints)
{
    public string Instructions() => Mission switch
    {
        CrocusMission.Radio => Loc.GetString("crocus-radio", ("interval", HoldInterval.TotalSeconds)),
        CrocusMission.Occupation => Loc.GetString("crocus-occupy", ("radius", Radius), ("interval", HoldInterval.TotalSeconds)),
        CrocusMission.Nanites => Loc.GetString("crocus-nanites", ("total", ShipmentSize)),
        CrocusMission.Blackout => Loc.GetString("crocus-blackout", ("interval", HoldInterval.TotalSeconds)),
        CrocusMission.Demolition => Loc.GetString("crocus-demolition", ("points", DemolitionPoints), ("fuse", Fuse.TotalSeconds)),
        _ => throw new ArgumentOutOfRangeException(),
    };
}

[Serializable, NetSerializable]
public sealed class CrocusMissionUpdate : EntityEventArgs
{
    public CrocusOrders Orders;
    public LocId? Site;
    public Vector2i Position;
    public TimeSpan Deadline;
    public int TsfScore;
    public int PdvScore;
    public CrocusControl Control;
    public TimeSpan NextCheck;
    public TimeSpan TsfHold;
    public TimeSpan PdvHold;
    public int Delivered;
    public TimeSpan? Detonation;
    public int Destroyed;
    public int Targets;
}

[Serializable, NetSerializable]
public sealed class CrocusReliefUpdate : EntityEventArgs
{
    public ProtoId<CrocusCivilianSitePrototype> Site;
    public NetEntity Ground;
    public TimeSpan Ceasefire;
    public TimeSpan? PoweredSince;
    public bool Restored;
    public bool ShelterSounded;
    public int Sirens;
    public int Patients;
}
