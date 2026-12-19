using System.Numerics;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.PowerTransmission;

[RegisterComponent, NetworkedComponent]
public sealed partial class PowerTransmissionLaserComponent : Component
{
    [DataField] public float TurnRate = 45f;
    [DataField] public float Acceleration = 30f;

    /// <summary>Sustained watts with stock capacitors. A link uses the lower terminal limit.</summary>
    [DataField("powerLimit")] public float BasePowerLimit = 500_000_000f;

    /// <summary>Power multiplier at rating 6. Intermediate ratings interpolate geometrically.</summary>
    [DataField] public float MaxCapacitorMultiplier = 4000f;

    [DataField] public LaserOptics Optics = new();

    public float CapacitorRating = 1f;
    public float PowerLimit => BasePowerLimit * MathF.Pow(MaxCapacitorMultiplier, UpgradeFraction(CapacitorRating));

    internal static float UpgradeFraction(float rating) => Math.Clamp((rating - 1f) / 5f, 0f, 1f);

    public EntityUid? Partner;
    public EntityUid? Beam;
    public EntityUid? Housing;
    public Angle? Bearing;
    public float Velocity;
    public bool Blocked;
    public bool AutoStart;
    public bool ShieldBlocked;
}

[DataDefinition, Serializable, NetSerializable]
public partial record struct LaserOptics()
{
    /// <summary>Outgoing coherence with stock manipulators, from 0 to 1. Manual fire always uses 0.</summary>
    [DataField("lockCoherence")] public float BaseLockCoherence = 0.5f;

    /// <summary>Controls how quickly upgraded manipulators close the gap to perfect lock at rating 6.</summary>
    [DataField] public float CoherenceExponent = 3f;

    /// <summary>Stock collection loss per metre and intrinsic free-beam spread. 0.00025 doubles perfect-lock draw at 4 km.</summary>
    [DataField("spreadPerMeter")] public float BaseSpreadPerMeter = 0.00025f;

    /// <summary>Each manipulator rating above stock multiplies incoming spread by this factor.</summary>
    [DataField] public float SpreadRatingMultiplier = 0.8f;

    /// <summary>Positive free beam dissipation coefficient. Higher values shorten reach at a given input.</summary>
    [DataField] public float Dissipation = 30f;

    /// <summary>Exponent applied to input in watts before converting to free beam range. Higher extends reach.</summary>
    [DataField] public float PowerExponent = 0.55f;

    public float ManipulatorRating = 1f;

    public readonly float LockCoherence => 1f - (1f - BaseLockCoherence) *
        MathF.Pow(1f - PowerTransmissionLaserComponent.UpgradeFraction(ManipulatorRating), CoherenceExponent);

    public readonly float ReceivingSpreadPerMeter =>
        BaseSpreadPerMeter * MathF.Pow(SpreadRatingMultiplier, ManipulatorRating - 1f);

    public readonly LaserPropagation Propagation(LaserOptics? receiver = null) =>
        new(this, receiver.HasValue ? 1f - Math.Clamp(LockCoherence, 0f, 1f) : 1f,
            receiver?.ReceivingSpreadPerMeter ?? BaseSpreadPerMeter);
}

public readonly record struct LaserPropagation(LaserOptics Optics, double FreeTravel, double Spread)
{
    private double Budget(double watts)
    {
        var power = Math.Pow(watts, Optics.PowerExponent);
        return power / (Optics.Dissipation + 2.0 * Optics.BaseSpreadPerMeter * power);
    }

    private double Watts(double budget)
    {
        if (budget <= 0)
            return 0;

        var denominator = 1 - 2.0 * Optics.BaseSpreadPerMeter * budget;
        return denominator <= 0 ? double.PositiveInfinity :
            Math.Pow(Optics.Dissipation * budget / denominator, 1.0 / Optics.PowerExponent);
    }

    public float Range(float watts) =>
        watts <= 0f ? 0f : FreeTravel == 0 ? float.PositiveInfinity : (float) (Budget(watts) / FreeTravel);

    public float Remaining(float watts, float distance)
    {
        if (watts <= 0f || distance <= 0f)
            return watts;

        var spread = 1.0 + Spread * distance;
        var remaining = FreeTravel == 0 ? watts : Watts(Budget(watts) - FreeTravel * distance);
        return (float) (remaining / spread);
    }

    public float Required(float demand, float distance)
    {
        if (demand <= 0f)
            return 0f;

        var watts = demand * (1.0 + Spread * distance);
        return (float) (FreeTravel == 0 ? watts : Watts(Budget(watts) + FreeTravel * distance));
    }
}

[RegisterComponent]
public sealed partial class PowerTransmissionConsoleComponent : Component;

[Serializable, NetSerializable]
public enum PowerTransmissionUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public readonly record struct LaserStation(NetEntity Id, Vector2 Position, bool Local, float Bearing,
    NetEntity? Partner, bool Turning, bool Blocked, bool AnchoredGrid, NetEntity? Beam, TimeSpan? StartedAt,
    float PowerLimit, LaserOptics Optics, float Draw, float Supply, bool Connected,
    bool ShieldBlocked, float ManualWatts, bool Emagged, float ShieldLoss = 0f);

[Serializable, NetSerializable]
public sealed class PowerTransmissionState(LaserStation[] stations) : BoundUserInterfaceState
{
    public readonly LaserStation[] Stations = stations;
}

[Serializable, NetSerializable]
public sealed class FirePowerLaserMessage(NetEntity source, float watts) : BoundUserInterfaceMessage
{
    public readonly NetEntity Source = source;
    public readonly float Watts = watts;
}

[Serializable, NetSerializable]
public sealed class TurnLaserMessage(NetEntity source, NetEntity? partner, float? bearing) : BoundUserInterfaceMessage
{
    public readonly NetEntity Source = source;
    public readonly NetEntity? Partner = partner;
    public readonly float? Bearing = bearing;
}
