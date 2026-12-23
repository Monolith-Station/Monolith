using System.Numerics;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.PowerTransmission;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class PowerTransmissionBeamComponent : Component
{
    public const float ChargeSeconds = 15f;
    public const float CutSeconds = 1f;
    public const float Muzzle = 3.58f;
    public const float Radius = 0.271f;

    [AutoNetworkedField] public Vector2 Start;
    [AutoNetworkedField] public Vector2 End;
    [AutoNetworkedField] public NetEntity StartEmitter;
    [AutoNetworkedField] public NetEntity EndEmitter;
    [AutoNetworkedField] public float FlowWatts;
    [AutoNetworkedField] public float RequestedWatts;
    [AutoNetworkedField] public BeamShieldMask[] ShieldMasks = [];
    [AutoNetworkedField, AutoPausedField] public TimeSpan StartedAt;
    [AutoNetworkedField, AutoPausedField] public TimeSpan? CutAt;

    public static (double Structural, double Heat, double Shock) DamagePerTick(float watts)
    {
        var scale = Math.Abs((double) watts) / 10_000_000;
        return (500 * scale, 2 * scale, 2 * scale);
    }

    public bool Manual => RequestedWatts > 0f;

    public LaserPropagation Propagation;

    public float ShieldLoss => ShieldMasks.Length == 0 ? 0f : ShieldMasks[^1].Blocked;

    public float PowerAt(float distance)
    {
        var blocked = 0f;
        foreach (var mask in ShieldMasks)
        {
            if (distance < mask.Distance)
                break;

            blocked = mask.Blocked;
        }

        return UnblockedPowerAt(distance) * (1f - blocked);
    }

    public float UnblockedPowerAt(float distance) =>
        Propagation.Remaining(MathF.Abs(FlowWatts), Manual ? distance - Muzzle : distance);

    public bool ChargedAt(TimeSpan time) => (time - StartedAt).TotalSeconds >= ChargeSeconds;

    public EntityUid Source;
    public EntityUid Receiver;
    public EntityUid Console;

    public TimeSpan? VisualCutAt;
    public float HelixSpeed = 0.6f;
    public float HelixPhase;
    public float FlowDirection = 1f;
    public double FlowTime;
}

[Serializable, NetSerializable]
public readonly record struct BeamShieldMask(NetEntity Shield, Vector2 Center, Angle Rotation, Vector2 Radii,
    float Distance, Vector2 Band, float Blocked);

public readonly record struct BeamSection(float Start, float End, float Left, float Right)
{
    public float Radius => (Right - Left) * 0.5f;
    public float Offset => (Left + Right) * 0.5f;
}

public sealed class BeamPath
{
    public readonly List<BeamSection> Sections = new();
    private const float Radius = PowerTransmissionBeamComponent.Radius;
    private float _end;

    public void Reset(float length, bool manual)
    {
        _end = manual ? length : length - PowerTransmissionBeamComponent.Muzzle;
        Sections.Clear();
        Sections.Add(new BeamSection(PowerTransmissionBeamComponent.Muzzle, _end, -Radius, Radius));
    }

    // Split only the strips that reach this shield. Surviving rays keep their lateral coordinates.
    public float Clip(BeamShieldMask mask)
    {
        var remaining = 0f;
        for (var i = Sections.Count - 1; i >= 0; i--)
        {
            var strip = Sections[i];
            if (strip.End != _end)
                continue;

            var left = Math.Max(strip.Left, mask.Band.X);
            var right = Math.Min(strip.Right, mask.Band.Y);
            if (left >= right || mask.Distance >= _end)
            {
                remaining += strip.Right - strip.Left;
                continue;
            }

            var at = Math.Max(strip.Start, mask.Distance);
            Sections[i] = strip with { End = at };
            if (left > strip.Left)
                Sections.Add(strip with { Start = at, Right = left });
            if (right < strip.Right)
                Sections.Add(strip with { Start = at, Left = right });
            remaining += (left - strip.Left) + (strip.Right - right);
        }

        return 1f - remaining / (2f * Radius);
    }
}

[Serializable, NetSerializable]
public sealed class SetPowerBeamMessage(NetEntity source, NetEntity partner, bool enabled) : BoundUserInterfaceMessage
{
    public readonly NetEntity Source = source;
    public readonly NetEntity Partner = partner;
    public readonly bool Enabled = enabled;
}
