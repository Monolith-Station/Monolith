using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Server.Power.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.Drill;
using Content.Shared._Mono.FireControl;
using Content.Shared.ActionBlocker;
using Content.Shared.Shuttles.Components;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Drill;

[RegisterComponent, UnsavedComponent]
public sealed partial class ActiveSurveyComponent : Component
{
    internal EntityUid Console;
    internal Enum Key = default!;
    internal EntityUid Ship;
    internal EntityUid? Drill;
    internal EntityCoordinates Origin;
    internal TimeSpan? ReadyAt;
    internal EntityUid Grid;
    internal NetEntity? Target;
    internal ProspectSample Sample = new();
    internal List<(ProspectRock Rock, LocId Ore)> Surface = new();
    internal List<ProspectPocket> Marks = new();
    internal LocId? Freed;

    internal bool CanCut(EntityUid ship, EntityUid cutter, bool weapon) => Ship == ship && (weapon || Drill == cutter);
}

public sealed partial class ProspectingSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;

    private TimeSpan _nextRefresh;

    public override void Initialize()
    {
        base.Initialize();
        InitializeCuts();
        InitializeLasers();
        SubscribeLocalEvent<ProspectingConsoleComponent, SurveyRequest>(OnSurvey);
        SubscribeLocalEvent<ProspectingConsoleComponent, BoundUIClosedEvent>(OnClosed);
    }

    private void OnSurvey(EntityUid uid, ProspectingConsoleComponent console, SurveyRequest args)
    {
        var actor = args.Actor;
        if (!CanOperate(uid, actor, args.UiKey) || Transform(uid).GridUid is not { } ship ||
            !TryComp<MapGridComponent>(ship, out var grid) || !HasComp<ShuttleComponent>(ship))
        {
            _ui.ServerSendUiMessage(uid, args.UiKey, new SurveyReadout { Status = SurveyStatus.Offline }, actor);
            return;
        }

        var survey = EnsureComp<ActiveSurveyComponent>(actor);
        if (survey.Console == uid && Equals(survey.Key, args.UiKey))
        {
            if (survey.ReadyAt != null)
                return;
        }
        else if (Exists(survey.Console))
            Send(actor, survey, SurveyStatus.Lost);

        survey.Console = uid;
        survey.Key = args.UiKey;
        survey.Ship = ship;
        survey.Grid = EntityUid.Invalid;
        survey.Target = args.Target;
        survey.Drill = FindDrill(ship, grid.LocalAABB.Center.X);
        survey.Origin = survey.Drill is { } drill
            ? Transform(drill).Coordinates
            : new EntityCoordinates(ship, new Vector2(grid.LocalAABB.Center.X, grid.LocalAABB.Top));
        survey.Surface.Clear();
        survey.Marks.Clear();
        survey.Freed = null;
        survey.ReadyAt = _timing.CurTime + console.ScanTime;
        Send(actor, survey, SurveyStatus.Scanning);
    }

    private EntityUid? FindDrill(EntityUid ship, float center)
    {
        EntityUid? best = null;
        var position = new Vector2(0f, float.NegativeInfinity);
        var query = EntityQueryEnumerator<ShipDrillComponent, ShipMiningToolComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out _, out var xform))
        {
            if (xform.ParentUid != ship || !xform.Anchored || !this.IsPowered(uid, EntityManager))
                continue;

            var candidate = xform.LocalPosition;
            if (candidate.Y > position.Y || candidate.Y == position.Y &&
                MathF.Abs(candidate.X - center) < MathF.Abs(position.X - center))
            {
                best = uid;
                position = candidate;
            }
        }

        return best;
    }

    private void OnClosed(EntityUid uid, ProspectingConsoleComponent console, BoundUIClosedEvent args)
    {
        if (TryComp<ActiveSurveyComponent>(args.Actor, out var survey) && survey.Console == uid && Equals(survey.Key, args.UiKey))
            RemComp<ActiveSurveyComponent>(args.Actor);
    }

    private bool CanOperate(EntityUid uid, EntityUid actor, Enum key)
    {
        if (!_ui.IsUiOpen(uid, key, actor) || !Transform(uid).Anchored || !this.IsPowered(uid, EntityManager))
            return false;

        return key switch
        {
            ShuttleConsoleUiKey.Key => TryComp<PilotComponent>(actor, out var pilot) && pilot.Console == uid,
            FireControlConsoleUiKey.Key => TryComp<FireControlConsoleComponent>(uid, out var guns) &&
                                           !guns.SharedWithShuttle && _blocker.CanInteract(actor, uid),
            _ => false,
        };
    }

    private bool CanSurvey(EntityUid actor, ActiveSurveyComponent survey,
        [NotNullWhen(true)] out ProspectingConsoleComponent? console)
    {
        return TryComp(survey.Console, out console) && Transform(survey.Console).GridUid == survey.Ship &&
               CanOperate(survey.Console, actor, survey.Key) &&
               (survey.Drill is not { } drill || HasComp<ShipDrillComponent>(drill) && HasComp<ShipMiningToolComponent>(drill) &&
                Transform(drill) is { Anchored: true } head && head.ParentUid == survey.Ship &&
                head.LocalPosition == survey.Origin.Position && this.IsPowered(drill, EntityManager));
    }

    public override void Update(float frameTime)
    {
        if (_cuts.Count != 0 || _timing.CurTime < _nextRefresh)
            return;

        _nextRefresh = _timing.CurTime + TimeSpan.FromMilliseconds(250);
        RefreshSurveys();
        RefreshLasers();
    }

    private void RefreshSurveys()
    {
        var query = EntityQueryEnumerator<ActiveSurveyComponent>();
        while (query.MoveNext(out var actor, out var survey))
        {
            if (!CanSurvey(actor, survey, out var console))
            {
                if (Exists(survey.Console))
                    Send(actor, survey, SurveyStatus.Offline);
                RemCompDeferred<ActiveSurveyComponent>(actor);
                continue;
            }

            if (survey.ReadyAt is { } end)
            {
                var velocity = _physics.GetMapLinearVelocity(survey.Origin);
                if (velocity.LengthSquared() > console.MaxSpeed * console.MaxSpeed)
                {
                    Send(actor, survey, SurveyStatus.TooFast, scanner: console);
                    RemCompDeferred<ActiveSurveyComponent>(actor);
                    continue;
                }

                if (_timing.CurTime < end)
                    continue;

                survey.ReadyAt = null;
                var contacts = Scan(survey, console);
                var status = survey.Grid == EntityUid.Invalid && survey.Target != null
                    ? SurveyStatus.Lost
                    : survey.Marks.Count + survey.Surface.Count == 0 ? SurveyStatus.Empty : SurveyStatus.Ready;
                Send(actor, survey, status, contacts, scanner: console);
            }
            else
            {
                var count = survey.Marks.Count + survey.Surface.Count;
                var collapsed = false;
                var grid = survey.Grid;
                if (!Visible(grid, survey.Console))
                {
                    survey.Marks.Clear();
                    survey.Surface.Clear();
                }
                else
                {
                    var origin = LocalOrigin(survey, grid);
                    for (var i = survey.Surface.Count - 1; i >= 0; i--)
                    {
                        var rock = survey.Surface[i].Rock;
                        if (Vector2.DistanceSquared(rock.Position, origin) > console.Range * console.Range || !Intact(rock, grid))
                            survey.Surface.RemoveAt(i);
                    }
                    for (var i = survey.Marks.Count - 1; i >= 0; i--)
                    {
                        var pocket = survey.Marks[i];
                        if (pocket.Spent || !InRange(pocket, origin, console.Range) ||
                            !Intact(pocket.Support, grid) || !IntactVeins(pocket))
                        {
                            collapsed |= pocket.Collapsed;
                            survey.Marks.RemoveAt(i);
                        }
                    }
                }

                var remaining = survey.Marks.Count + survey.Surface.Count;
                if (remaining == count)
                    continue;

                Send(actor, survey, survey.Freed == null && !collapsed && remaining == 0 ? SurveyStatus.Lost : SurveyStatus.Ready,
                    collapsed: collapsed);
                survey.Freed = null;
            }

            if (survey.Marks.Count + survey.Surface.Count == 0)
                RemCompDeferred<ActiveSurveyComponent>(actor);
        }
    }

    private static Vector2[] Positions(ProspectRock[] rocks) => Array.ConvertAll(rocks, static rock => rock.Position);

    private SeamProgress CutProgress(ProspectPocket pocket) =>
        new(pocket.Index, pocket.NextCleared, _gather.Fracture(pocket.Support.Uid));

    private void Send(EntityUid actor, ActiveSurveyComponent survey, SurveyStatus status, SurveyContact[]? contacts = null,
        bool collapsed = false, ProspectingConsoleComponent? scanner = null)
    {
        var message = new SurveyReadout
        {
            Status = status,
            Freed = survey.Freed,
            Contacts = contacts,
            Collapsed = collapsed,
            MaxSurveySpeed = scanner?.MaxSpeed ?? 0f,
            SurveyRange = scanner?.Range ?? 0f,
        };
        if (contacts != null || status == SurveyStatus.TooFast)
            message.Origin = GetNetCoordinates(survey.Origin);
        if (status is SurveyStatus.Ready or SurveyStatus.Empty && survey.Grid != EntityUid.Invalid)
            message.Asteroid = GetNetEntity(survey.Grid);

        if (status == SurveyStatus.Ready && TryComp<ProspectableAsteroidComponent>(survey.Grid, out var asteroid))
        {
            var counts = new Dictionary<LocId, int>();
            foreach (var (_, ore) in survey.Surface)
                counts[ore] = counts.GetValueOrDefault(ore) + 1;
            message.Surface = new SurfaceReading[counts.Count];
            var index = 0;
            foreach (var (ore, count) in counts)
                message.Surface[index++] = new SurfaceReading(ore, count, survey.Sample.Concentration(ore));

            if (survey.Drill is { } drill && TryComp<ShipDrillComponent>(drill, out var head))
            {
                message.Drill = GetNetEntity(drill);
                message.DrillOffsets = head.DrillOffsets;
                message.DrillSize = head.DrillSize;
            }
            message.Marks = new SeamMark[survey.Marks.Count];
            for (var i = 0; i < survey.Marks.Count; i++)
            {
                var pocket = survey.Marks[i];
                var ore = asteroid.Ores[pocket.Ore];
                message.Marks[i] = new SeamMark(Positions(pocket.Steps), Positions(pocket.Veins), ore, survey.Sample.Concentration(ore))
                {
                    Progress = CutProgress(pocket),
                };
            }
        }
        _ui.ServerSendUiMessage(survey.Console, survey.Key, message, actor);
    }
}
