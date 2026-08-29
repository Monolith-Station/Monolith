using Robust.Shared.Serialization;

namespace Content.Shared.Shuttles.Components
{
    [Serializable, NetSerializable]
    public enum ThrusterVisualState : byte
    {
        State,
        Thrusting,
        BurnPitch, // Mono
        PlanetTransit,
    }

    [Serializable, NetSerializable]
    public sealed class ThrusterToggleMessage : BoundUserInterfaceMessage;
}
