using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sensors;

[Serializable, NetSerializable]
public enum SensorsUiKey : byte
{
    Key
}

[Serializable, NetSerializable]
public sealed class SensorsBuiState : BoundUserInterfaceState
{
    public const int MaxDatalinkCodes = 8;
    public bool FireControl;
    public List<SensorContactDto> Contacts = new();
    public List<SensorHardwareDto> Hardware = new();
    public List<ChaffInterferenceArcDto> ChaffArcs = new();
    public List<string> DatalinkCodes = new();
    public float GridWorldRotationDegrees;
}

[Serializable, NetSerializable]
public sealed class SensorContactDto
{
    public NetEntity Target;
    public string? Name;
    public float Range;
    public float BearingDegrees;
    public SensorContactFlags Sources;
    public bool HasRadarReturn => (Sources & SensorContactFlags.Lost) == 0 &&
        (Sources & (SensorContactFlags.ActiveRadar | SensorContactFlags.Decoy)) != 0;
    public float Rcs;
    public float IrSignature;
    public float ActiveRadarWatts;
    public EntProtoId[]? Emitters;
    public TimeSpan LastSeen;
    public bool IsDatalink;
    public bool IsIlluminator;
}

[Serializable, NetSerializable]
public sealed class SensorHardwareDto
{
    public NetEntity Entity;
    public string Name = string.Empty;
    public SensorType SensorType;
    public bool Enabled;
    public bool ActiveMode;
    public bool Powered;
    public float Sensitivity;
    public float ArcDegrees;
    public float ArcOffset;
    public float TransmitWatts;
    public bool ArcConfigurable;
    public bool GridRelativeArc;
    public bool CanAutoTrack;
    public bool AutoTrack;
}

[Serializable, NetSerializable]
public sealed class SensorsSetEmconMessage : BoundUserInterfaceMessage
{
    public NetEntity Sensor;
    public bool? Enabled;
    public bool? ActiveMode;
    public bool? AutoTrack;
}

[Serializable, NetSerializable]
public sealed class SensorsSetArcMessage : BoundUserInterfaceMessage
{
    public NetEntity Sensor;
    public float ArcOffsetDegrees;
}

[Serializable, NetSerializable]
public sealed class SensorsSetDatalinkMessage : BoundUserInterfaceMessage
{
    public List<string> Codes = new();
}

[Serializable, NetSerializable]
public sealed class SensorsToggleHardwareMessage : BoundUserInterfaceMessage
{
    public NetEntity Sensor;
    public bool? Enabled;
    public bool? ActiveMode;
}

[Serializable, NetSerializable]
public sealed class ChaffInterferenceArcDto
{
    public float CenterDegrees;
    public float WidthDegrees;
    public float Intensity;
}
