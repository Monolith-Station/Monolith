using System.Numerics;
using Content.Shared._Mono.Sector.Datums;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Salvage;

[Serializable, NetSerializable]
public enum WreckSurveyUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed record WreckSurveyLead(NetEntity Recorder, string Hull, string Signal, Vector2 Position, int Reward, bool Anomaly)
{
    public string Sector
    {
        get
        {
            var (x, y) = SectorGrid.FromWorld(Position);
            return Loc.GetString("strategic-ui-sector", ("x", x), ("y", y));
        }
    }

    public string Coordinates => Loc.GetString("strategic-ui-coords",
        ("x", Position.X.ToString("F0")), ("y", Position.Y.ToString("F0")));
}

[Serializable, NetSerializable]
public sealed class WreckSurveyState(List<WreckSurveyLead> leads) : BoundUserInterfaceState
{
    public List<WreckSurveyLead> Leads = leads;
}

[Serializable, NetSerializable]
public sealed class WreckSurveyFixRequest(NetEntity recorder) : BoundUserInterfaceMessage
{
    public NetEntity Recorder = recorder;
}
