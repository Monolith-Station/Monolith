using Content.Server.NPC.Systems;
using Content.Shared.Physics;
using Robust.Shared.Audio;

namespace Content.Server.NPC.Components;

/// <summary>
/// Added to an NPC doing ranged combat.
/// </summary>
[RegisterComponent]
public sealed partial class NPCRangedCombatComponent : Component
{
    // Mono Start
    internal DeckFire DeckFire;
    internal EntityUid DeckGun;
    internal Content.Shared.Projectiles.SharedProjectileSystem.ZShot? DeckShot;
    // Mono End

    [ViewVariables]
    public EntityUid Target;

    [ViewVariables]
    public CombatStatus Status = CombatStatus.Normal;

    // Most of the below is to deal with turrets.

    /// <summary>
    /// If null it will instantly turn.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)] public Angle? RotationSpeed;

    /// <summary>
    /// Maximum distance, between our rotation and the target's, to consider shooting it.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public Angle AccuracyThreshold = Angle.FromDegrees(30);

    /// <summary>
    /// How long until the last line of sight check.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public float LOSAccumulator = 0f;

    /// <summary>
    ///  Is the target still considered in LOS since the last check.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public bool TargetInLOS = false;

    /// <summary>
    /// If true, only opaque objects will block line of sight.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    // ReSharper disable once InconsistentNaming
    public bool UseOpaqueForLOSChecks = false;

    /// <summary>
    /// Delay after target is in LOS before we start shooting.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public float ShootDelay = 0.2f;

    [ViewVariables(VVAccess.ReadWrite)]
    public float ShootAccumulator;

    /// <summary>
    /// Mono - accept having to fire for up to this many seconds to destroy an obstacle.
    /// </summary>
    public float ShotsThreshold = 2;

    /// <summary>
    /// Sound to play if the target enters line of sight.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite)]
    public SoundSpecifier? SoundTargetInLOS;

    // Mono
    /// <summary>
    /// Use this collision group to check if target is in line of sight.
    /// </summary>
    [ViewVariables]
    public CollisionGroup ObstructedMask;

    // Mono
    /// <summary>
    /// Ignore entities that don't collide with this mask for LOS check purposes.
    /// </summary>
    [ViewVariables]
    public CollisionGroup BulletMask;
}
