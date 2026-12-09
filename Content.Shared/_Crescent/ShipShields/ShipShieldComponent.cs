using Robust.Shared.Prototypes; // Mono
using Content.Shared.Damage; // Mono

namespace Content.Shared._Crescent.ShipShields;

[RegisterComponent]
public sealed partial class ShipShieldComponent : Component
{
    public EntityUid? Source;
    public EntityUid Shielded;
}

// Mono - event for handling shield hitscan damage logic
[ByRefEvent]
public record struct ShieldDeflectedHitscanEvent(DamageSpecifier Damage);

// Mono - event for handling shield damage of explosions that hitscans spawn
[ByRefEvent]
public record struct ShieldDeflectedHitscanExplosionEvent(EntProtoId HitscanEntity);
