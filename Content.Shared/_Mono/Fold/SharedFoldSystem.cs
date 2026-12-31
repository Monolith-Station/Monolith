using System.Numerics;
using Content.Shared.CombatMode;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Movement.Pulling.Events;
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Wieldable;
using Content.Shared.Wall;
using Content.Shared.Tag;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Shared._Mono.Fold;

public abstract partial class SharedFoldSystem : EntitySystem
{
    [Dependency] protected SharedTransformSystem Xforms = default!;
    [Dependency] protected IGameTiming Timing = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private OccluderSystem _occluders = default!;
    [Dependency] private SharedGunSystem _guns = default!;
    [Dependency] private SharedCombatModeSystem _combat = default!;
    [Dependency] private TagSystem _tags = default!;

    private const float ResetDuration = 0.25f;
    private EntityUid? _secondary;
    protected readonly record struct Face(EntityUid Wall, NetEntity Gun, uint Sequence, bool Second, Color Color, Vector2 Normal);

    protected readonly record struct Mouth(MapCoordinates Center, Vector2 Normal)
    {
        public Vector2 Tangent => new(-Normal.Y, Normal.X);
        public Angle TurnTo(Mouth exit) => exit.Normal.ToAngle() - (-Normal).ToAngle();
    }

    protected readonly List<Face> Faces = new();

    public override void Initialize()
    {
        base.Initialize();
        InitializeShots();
        CommandBinds.Builder
            .Bind(EngineKeyFunctions.UseSecondary, new PointerInputCmdHandler(OnSecondary))
            .Register<SharedFoldSystem>();
        SubscribeLocalEvent<FoldProjectorComponent, GunShotEvent>(OnShot);
        SubscribeLocalEvent<FoldProjectorComponent, UseInHandEvent>(OnUse, before: [typeof(SharedWieldableSystem)]);
        SubscribeLocalEvent<FoldProjectorComponent, ActivateInWorldEvent>(OnActivate);
        SubscribeLocalEvent<FoldSurfaceComponent, AnchorStateChangedEvent>(OnAnchor);
        SubscribeLocalEvent<FoldSurfaceComponent, ComponentRemove>((uid, _, _) => ReleasePulls(uid));
        SubscribeLocalEvent<FoldProjectorComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<FoldSurfaceComponent, PreventCollideEvent>(OnContact);
        SubscribeLocalEvent<FoldPullComponent, PullStoppedMessage>((uid, _, _) => RemComp<FoldPullComponent>(uid));
        SubscribeLocalEvent<PhysicsUpdateBeforeSolveEvent>(BeforeSolve);
        SubscribeLocalEvent<PhysicsUpdateAfterSolveEvent>(AfterSolve);
    }

    public override void Shutdown()
    {
        CommandBinds.Unregister<SharedFoldSystem>();
        base.Shutdown();
    }

    private bool OnSecondary(in PointerInputCmdHandler.PointerInputCmdArgs args)
    {
        if (args.Session?.AttachedEntity is not { } user || !_combat.IsInCombatMode(user) ||
            !_guns.TryGetGun(user, out var gun) || !HasComp<FoldProjectorComponent>(gun) ||
            !args.Coordinates.IsValid(EntityManager))
            return false;

        var aim = Xforms.ToMapCoordinates(args.Coordinates);
        if (aim.MapId != Transform(user).MapID || !float.IsFinite(aim.Position.LengthSquared()))
            return false;

        _secondary = gun.Owner;
        try
        {
            _guns.AttemptShoot(user, gun, gun.Comp, Xforms.ToCoordinates(user, aim));
        }
        finally
        {
            _secondary = null;
        }
        return false;
    }

    private void OnUse(Entity<FoldProjectorComponent> gun, ref UseInHandEvent args)
    {
        if (!args.Handled)
            args.Handled = Reset(gun, true);
    }

    private void OnActivate(Entity<FoldProjectorComponent> gun, ref ActivateInWorldEvent args)
    {
        if (!args.Handled)
            args.Handled = Reset(gun, false);
    }

    private bool Reset(Entity<FoldProjectorComponent> gun, bool allowWield)
    {
        if (gun.Comp.NextReset > Timing.CurTime)
            return true;

        if (!Close(gun) && allowWield)
            return false;

        gun.Comp.NextReset = Timing.CurTime + TimeSpan.FromSeconds(ResetDuration);
        Dirty(gun);
        if (TryComp<GunComponent>(gun, out var weapon) && weapon.NextFire < gun.Comp.NextReset)
        {
            weapon.NextFire = gun.Comp.NextReset;
            DirtyField(gun.Owner, weapon, nameof(GunComponent.NextFire));
        }

        return true;
    }

    private void OnShot(Entity<FoldProjectorComponent> gun, ref GunShotEvent args)
    {
        gun.Comp.Sequence++;
        gun.Comp.Second = _secondary == gun.Owner;
        Dirty(gun);
        UpdateProjector(gun);

        var start = Xforms.GetMapCoordinates(args.User);
        var target = Xforms.ToMapCoordinates(args.ToCoordinates);
        var delta = target.Position - start.Position;
        if (start.MapId != target.MapId || delta.LengthSquared() < 0.0001f || !float.IsFinite(delta.LengthSquared()))
            return;

        var direction = Vector2.Normalize(delta);
        var hit = Trace(start, direction, gun.Comp.Range, args.User);
        if (Timing.IsFirstTimePredicted)
            Beam(args.User, new FoldTraceEvent(start, hit?.HitPos ?? start.Position + direction * gun.Comp.Range, gun.Comp.CurrentColor));

        if (hit is not { } result || !_tags.HasTag(result.HitEntity, "Wall"))
            return;

        var wall = Transform(result.HitEntity);
        if (!wall.Anchored || wall.GridUid is not { } grid)
            return;

        var local = (-Xforms.GetWorldRotation(grid)).RotateVec(result.HitPos - Xforms.GetWorldPosition(wall));
        var normal = MathF.Abs(local.X) > MathF.Abs(local.Y)
            ? new Vector2(MathF.Sign(local.X), 0)
            : new Vector2(0, MathF.Sign(local.Y));
        if (normal == Vector2.Zero)
            return;

        var face = new Face(result.HitEntity, GetNetEntity(gun.Owner), gun.Comp.Sequence, gun.Comp.Second, gun.Comp.CurrentColor, normal);
        if (Vector2.Dot(direction, GetMouth(face).Normal) < 0f)
            Open(face);
    }

    public RayCastResults? Trace(MapCoordinates start, Vector2 direction, float range, EntityUid shooter)
    {
        const int mask = (int) (CollisionGroup.Impassable | CollisionGroup.BulletImpassable);
        // First-hit traversal is tree order, not distance order. Stop at the first occupied segment.
        for (var offset = 0f; offset < range; offset += 64f)
        {
            var ray = new CollisionRay(start.Position + direction * offset, direction, mask);
            foreach (var hit in _physics.IntersectRay(start.MapId, ray, Math.Min(64f, range - offset), shooter, false))
            {
                if (!IsMount(hit.HitEntity))
                    return new RayCastResults(hit.Distance + offset, hit.HitPos, hit.HitEntity);
            }
        }
        return null;
    }

    private bool IsWallLight(EntityUid uid) =>
        TryComp<PlacementReplacementComponent>(uid, out var placement) && placement.Key == "lights";

    private bool IsMount(EntityUid uid) => HasComp<WallMountComponent>(uid) || IsWallLight(uid);

    private bool IsMounted(Face face) =>
        TryComp(face.Wall, out TransformComponent? wall) && wall.Anchored && wall.GridUid != null;

    protected virtual void UpdateProjector(Entity<FoldProjectorComponent> gun) { }

    protected abstract void Beam(EntityUid user, FoldTraceEvent trace);

    private void Open(Face face)
    {
        if (TryComp<FoldSurfaceComponent>(face.Wall, out var existing) &&
            (existing.Projector != face.Gun || existing.Second != face.Second))
            return;

        var query = AllEntityQuery<FoldSurfaceComponent>();
        while (query.MoveNext(out var wall, out var old))
        {
            if (wall != face.Wall && old.Projector == face.Gun && old.Second == face.Second)
                RemComp<FoldSurfaceComponent>(wall);
        }

        if (existing != null)
            ReleasePulls(face.Wall);

        var surface = EnsureComp<FoldSurfaceComponent>(face.Wall);
        surface.Projector = face.Gun;
        surface.Sequence = face.Sequence;
        surface.Second = face.Second;
        surface.Color = face.Color;
        surface.Normal = face.Normal;
        Dirty(face.Wall, surface);
    }

    private void OnAnchor(Entity<FoldSurfaceComponent> wall, ref AnchorStateChangedEvent args)
    {
        if (!Timing.ApplyingState && !args.Anchored)
            RemCompDeferred<FoldSurfaceComponent>(wall);
    }

    private void OnShutdown(Entity<FoldProjectorComponent> gun, ref ComponentShutdown args)
    {
        if (Timing.ApplyingState || IsClientSide(gun.Owner))
            return;

        Close(gun, deferred: true);
    }

    private bool Close(Entity<FoldProjectorComponent> gun, bool deferred = false)
    {
        var closed = false;
        var id = GetNetEntity(gun.Owner);
        var query = AllEntityQuery<FoldSurfaceComponent>();
        while (query.MoveNext(out var wall, out var surface))
        {
            if (surface.Projector != id)
                continue;

            closed = true;
            if (deferred)
                RemCompDeferred<FoldSurfaceComponent>(wall);
            else
                RemComp<FoldSurfaceComponent>(wall);
        }

        return closed;
    }

    protected void Collect()
    {
        Faces.Clear();
        var query = EntityQueryEnumerator<FoldSurfaceComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var surface, out var xform))
        {
            if (xform.Anchored && xform.GridUid != null && surface.Sequence != 0)
                Faces.Add(new Face(uid, surface.Projector, surface.Sequence, surface.Second, surface.Color, surface.Normal));
        }
    }

    protected Mouth GetMouth(Face face)
    {
        var wall = Transform(face.Wall);
        var normal = Xforms.GetWorldRotation(wall.GridUid!.Value).RotateVec(face.Normal);
        return new Mouth(new MapCoordinates(Xforms.GetWorldPosition(wall) + normal * 0.5f, wall.MapID), normal);
    }

    protected bool Partner(Face face, out Face other)
    {
        foreach (var candidate in Faces)
        {
            if (candidate.Gun == face.Gun && candidate.Second != face.Second &&
                Transform(candidate.Wall).MapID == Transform(face.Wall).MapID)
            {
                other = candidate;
                return true;
            }
        }
        other = default;
        return false;
    }

    protected bool Visible(MapCoordinates viewer, EntityUid? observer, Mouth mouth, float range = 16f)
    {
        var delta = viewer.Position - mouth.Center.Position;
        var distance = Vector2.Dot(delta, mouth.Normal);
        if (viewer.MapId != mouth.Center.MapId || delta.LengthSquared() > range * range || distance < -0.01f)
            return false;

        // At the crossing plane the eye is inside the wall's padded ray bounds.
        if (distance <= 0.08f && MathF.Abs(Vector2.Dot(delta, mouth.Tangent)) <= 0.49f)
            return true;

        var target = new MapCoordinates(mouth.Center.Position + mouth.Normal * 0.06f, viewer.MapId);
        return _occluders.InRangeUnoccluded(viewer, target, range, observer,
            static (occluder, user) => occluder.Owner == user);
    }
}
