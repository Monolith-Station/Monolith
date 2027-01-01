using Content.Shared.FixedPoint;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Plumbing;

public static class SharedPlumbingPillPress
{
    public static (FixedPoint2 East, FixedPoint2 West) SplitDose(uint dosage, float eastPercent)
    {
        var east = FixedPoint2.FromHundredths((int)MathF.Round(dosage * eastPercent));
        return (east, FixedPoint2.New((int)dosage) - east);
    }
}

[Serializable, NetSerializable]
public enum PillPressOutputMode : byte
{
    Pill,
    Patch,
}

[Serializable, NetSerializable]
public enum PlumbingPillPressUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class PlumbingPillPressBoundUserInterfaceState : BoundUserInterfaceState
{
    public FixedPoint2 BufferVolume { get; }
    public uint Dosage { get; }
    public PillPressOutputMode OutputMode { get; }
    public uint PillType { get; }
    public bool Enabled { get; }

    public bool MixingEnabled { get; }
    public float InletRatioEast { get; }
    public float InletRatioWest { get; }
    public FixedPoint2 StagingEastVolume { get; }
    public FixedPoint2 StagingWestVolume { get; }

    public PlumbingPillPressBoundUserInterfaceState(
        FixedPoint2 bufferVolume,
        uint dosage,
        PillPressOutputMode outputMode,
        uint pillType,
        bool enabled,
        bool mixingEnabled,
        float inletRatioEast,
        float inletRatioWest,
        FixedPoint2 stagingEastVolume,
        FixedPoint2 stagingWestVolume)
    {
        BufferVolume = bufferVolume;
        Dosage = dosage;
        OutputMode = outputMode;
        PillType = pillType;
        Enabled = enabled;
        MixingEnabled = mixingEnabled;
        InletRatioEast = inletRatioEast;
        InletRatioWest = inletRatioWest;
        StagingEastVolume = stagingEastVolume;
        StagingWestVolume = stagingWestVolume;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingPillPressToggleMessage : BoundUserInterfaceMessage
{
    public bool Enabled { get; }

    public PlumbingPillPressToggleMessage(bool enabled)
    {
        Enabled = enabled;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingPillPressSetDosageMessage : BoundUserInterfaceMessage
{
    public uint Dosage { get; }

    public PlumbingPillPressSetDosageMessage(uint dosage)
    {
        Dosage = dosage;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingPillPressSetOutputModeMessage : BoundUserInterfaceMessage
{
    public PillPressOutputMode OutputMode { get; }

    public PlumbingPillPressSetOutputModeMessage(PillPressOutputMode outputMode)
    {
        OutputMode = outputMode;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingPillPressSetPillTypeMessage : BoundUserInterfaceMessage
{
    public uint PillType { get; }

    public PlumbingPillPressSetPillTypeMessage(uint pillType)
    {
        PillType = pillType;
    }
}

[Serializable, NetSerializable]
public sealed class PlumbingPillPressSetMixingMessage : BoundUserInterfaceMessage
{
    public bool MixingEnabled { get; }

    public PlumbingPillPressSetMixingMessage(bool mixingEnabled)
    {
        MixingEnabled = mixingEnabled;
    }
}

[Serializable, NetSerializable]
public enum PillPressInlet : byte
{
    East,
    West,
}

[Serializable, NetSerializable]
public sealed class PlumbingPillPressSetInletRatioMessage : BoundUserInterfaceMessage
{
    public PillPressInlet Inlet { get; }
    public float Ratio { get; }

    public PlumbingPillPressSetInletRatioMessage(PillPressInlet inlet, float ratio)
    {
        Inlet = inlet;
        Ratio = ratio;
    }
}
