namespace Content.Shared._Mono.Sector.Datums;

[ByRefEvent]
public record struct FlatpackUnpackAttemptEvent(EntityUid User, EntityUid Grid, bool Cancelled = false);

[ByRefEvent]
public readonly record struct FlatpackUnpackedEvent(EntityUid Equipment, EntityUid Grid);
