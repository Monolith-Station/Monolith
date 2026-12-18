using Robust.Shared.Prototypes; // Mono
using Content.Shared.Damage; // Mono
using Robust.Shared.Map; // Mono
using System.Numerics; // Mono

namespace Content.Shared._Crescent.ShipShields;

[RegisterComponent]
public sealed partial class ShipShieldComponent : Component
{
    public EntityUid? Source;
    public EntityUid Shielded;
}

// Mono - event for handling shield hitscan damage logic
[ByRefEvent]
public record struct ShieldDeflectedHitscanEvent(DamageSpecifier Damage, EntityCoordinates Origin, Vector2 Offset); // Mono

// Mono - event for handling shield damage of explosions that hitscans spawn
[ByRefEvent]
public record struct ShieldDeflectedHitscanExplosionEvent(EntProtoId HitscanEntity);
