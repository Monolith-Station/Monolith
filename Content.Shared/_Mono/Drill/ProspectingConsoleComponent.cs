using System.Numerics;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Drill;

[RegisterComponent]
public sealed partial class ProspectingConsoleComponent : Component
{
    [DataField(required: true)]
    public float Range;

    [DataField(required: true)]
    public TimeSpan ScanTime;

    [DataField(required: true)]
    public float MaxSpeed;
}

[Serializable, NetSerializable]
public sealed class SurveyRequest : BoundUserInterfaceMessage
{
    public NetEntity? Target;
}

[Serializable, NetSerializable]
public record struct SurveyContact(NetEntity Asteroid, ushort Bearing, float Range);

[Serializable, NetSerializable]
public record struct SurfaceReading(LocId Ore, int Count, float Concentration);

[Serializable, NetSerializable]
public sealed record SeamMark(Vector2[] Steps, Vector2[] Veins, LocId Ore, float Concentration)
{
    public Vector2 Entry => Steps[0];
    public Vector2 Support => Steps[Index];
    public SeamProgress Progress;
    public byte Index => Progress.Index;
    public bool NextCleared => Progress.NextCleared;
    public byte Fracture => Progress.Fracture;
}

[Serializable, NetSerializable]
public record struct SeamProgress(byte Index, bool NextCleared, byte Fracture);

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(fieldDeltas: true), UnsavedComponent]
public sealed partial class LaserSurveyComponent : Component
{
    public override bool SendOnlyToOwner => true;

    [AutoNetworkedField] public EntityUid Tool;
    [AutoNetworkedField] public EntityUid Grid;
    [AutoNetworkedField] public Vector2[] Steps = [];
    [AutoNetworkedField] public Vector2[] Veins = [];
    [AutoNetworkedField] public LocId Ore;
    [AutoNetworkedField] public SeamProgress Progress;
}

[Serializable, NetSerializable]
public enum SurveyStatus : byte
{
    Ready,
    Scanning,
    Offline,
    TooFast,
    Empty,
    Lost,
}

[Serializable, NetSerializable]
public abstract class SurveyUpdate : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class SeamFracture : SurveyUpdate
{
    public NetEntity Asteroid;
    public Vector2 Entry;
    public SeamProgress Progress;
}

[Serializable, NetSerializable]
public sealed class SurveyReadout : SurveyUpdate
{
    public SurveyStatus Status;
    public LocId? Freed;
    public bool Collapsed;
    public NetEntity Asteroid;
    public SurveyContact[]? Contacts;
    public NetCoordinates? Origin;
    public float MaxSurveySpeed;
    public float SurveyRange;
    public NetEntity? Drill;
    public Vector2 DrillOffsets;
    public Vector2 DrillSize;
    public SurfaceReading[] Surface = [];
    public SeamMark[] Marks = [];
}
