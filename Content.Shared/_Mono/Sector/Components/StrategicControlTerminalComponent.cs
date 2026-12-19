namespace Content.Shared._Mono.Sector.Components;

[RegisterComponent]
public sealed partial class StrategicControlTerminalComponent : Component
{
    [DataField(required: true)]
    public float ClaimTimeMultiplier;

    [DataField(required: true)]
    public float HostileTimeMultiplier;

    public TimeSpan CaptureDuration(StrategicOutpostComponent outpost)
    {
        var multiplier = outpost.Owner == null ? ClaimTimeMultiplier : HostileTimeMultiplier;
        return TimeSpan.FromSeconds(Math.Max(1, outpost.ClaimDuration * multiplier));
    }
}
