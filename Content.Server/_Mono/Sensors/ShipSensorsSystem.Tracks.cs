namespace Content.Server._Mono.Sensors;

public sealed partial class ShipSensorsSystem
{
    private uint _nextAnonymousTrack = 0x8000_0000;

    private string GetTrackDesignation(EntityUid target, string? designation = null)
    {
        if (!string.IsNullOrWhiteSpace(designation))
            return designation;

        var track = EnsureComp<AnonymousTrackComponent>(target);
        if (track.Designation != null)
            return track.Designation;

        var id = _nextAnonymousTrack++;
        return track.Designation = $"{id >> 16:X4}-{id & 0xFFFF:X4}";
    }
}
