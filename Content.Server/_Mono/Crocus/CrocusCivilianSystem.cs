using Content.Server.Chat.Managers;
using Content.Server.GameTicking;
using Content.Server.Popups;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared._Mono.Crocus;
using Content.Shared.Buckle.Components;
using Content.Shared.Damage;
using Content.Shared.DeviceLinking.Components;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;
using Content.Shared.Interaction;
using Content.Shared.Mind;
using Content.Shared.Mobs.Systems;
using Content.Shared.Power;
using Content.Shared.Roles.Jobs;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Crocus;

public sealed partial class CrocusCivilianSystem : EntitySystem
{
    [Dependency] private ApcSystem _apc = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private MobStateSystem _mob = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedJobSystem _jobs = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedMindSystem _minds = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundStartedEvent>(OnRoundStarted);
        SubscribeLocalEvent<CrocusEvacSirenComponent, ActivateInWorldEvent>(OnActivate);
        SubscribeLocalEvent<CrocusEvacSirenComponent, PowerChangedEvent>(OnPowerChanged);
        SubscribeLocalEvent<CrocusEvacSirenComponent, EntityTerminatingEvent>(OnSirenLost);
        SubscribeLocalEvent<CrocusTriageComponent, StrapAttemptEvent>(OnStrapAttempt);
        SubscribeLocalEvent<CrocusTriageComponent, StrappedEvent>(OnStrapped);
    }

    private void OnRoundStarted(RoundStartedEvent args)
    {
        var query = EntityQueryEnumerator<CrocusCivilianComponent, ActiveGameRuleComponent>();
        if (!query.MoveNext(out var rule, out var civilians, out _) || civilians.Map != null ||
            !_map.TryGetMap(_ticker.DefaultMap, out var map) || !TryComp<MapGridComponent>(map, out var grid))
            return;

        var site = _prototypes.Index(civilians.Site);
        var ops = Comp<CrocusOperationsComponent>(rule);
        ops.EvacuationAt = _ticker.RoundStartTimeSpan + ops.RoundDuration - site.EvacuationLeadTime;

        foreach (var uid in _map.GetAnchoredEntities(map.Value, grid, site.BreakerTile))
        {
            if (!TryComp<ApcComponent>(uid, out var apc))
                continue;

            if (apc.MainBreakerEnabled)
                _apc.ApcToggleBreaker(uid, apc);

            civilians.Map = map.Value;
            civilians.ShelterSiren = SpawnAtPosition(site.Siren, new EntityCoordinates(map.Value, site.ShelterSiren));
            var hospital = SpawnAtPosition(site.Siren, new EntityCoordinates(map.Value, site.HospitalSiren));
            Comp<CrocusEvacSirenComponent>(civilians.ShelterSiren).Rule = rule;
            Comp<CrocusEvacSirenComponent>(hospital).Rule = rule;
            var bed = SpawnAtPosition(site.Bed, new EntityCoordinates(map.Value, site.Triage));
            Comp<CrocusTriageComponent>(bed).Rule = rule;
            foreach (var (item, pos) in site.Supplies)
                SpawnAtPosition(item, new EntityCoordinates(map.Value, pos));
            return;
        }

        Log.Warning($"Missing Crocus shelter APC at {site.BreakerTile}.");
    }

    private bool IsCivilian(EntityUid mob, CrocusCivilianSitePrototype site)
    {
        return _minds.TryGetMind(mob, out var mind, out _) && _jobs.MindHasJobWithId(mind, site.Job);
    }

    public void CallEvacuation(EntityUid rule)
    {
        if (!TryComp<CrocusCivilianComponent>(rule, out var civilians))
            return;

        var site = _prototypes.Index(civilians.Site);
        var minutes = site.EvacuationLeadTime.TotalMinutes;
        var pickup = Loc.GetString("crocus-civilian-evacuate", ("minutes", minutes));
        var stats = Comp<CrocusStatisticsComponent>(rule);
        var ceasefire = Loc.GetString("crocus-ceasefire", ("minutes", minutes),
            ("tsf", stats.Tsf.Score), ("pdv", stats.Pdv.Score));
        var actors = EntityQueryEnumerator<ActorComponent>();
        while (actors.MoveNext(out var mob, out var actor))
        {
            if (!_mob.IsAlive(mob))
                continue;

            if (HasComp<CrocusDeploymentComponent>(mob))
                _chat.DispatchServerMessage(actor.PlayerSession, ceasefire);
            else if (IsCivilian(mob, site))
                _chat.DispatchServerMessage(actor.PlayerSession, pickup);
        }
    }

    private void OnPowerChanged(Entity<CrocusEvacSirenComponent> ent, ref PowerChangedEvent args)
    {
        if (!TryComp<CrocusCivilianComponent>(ent.Comp.Rule, out var civilians) || civilians.ShelterSiren != ent.Owner)
            return;

        var since = args.Powered ? civilians.PoweredSince ?? _timing.CurTime : (TimeSpan?) null;
        if (since == civilians.PoweredSince)
            return;

        civilians.Restored |= args.Powered;
        civilians.PoweredSince = since;
        UpdateRelief(ent.Comp.Rule, civilians);
    }

    private void OnSirenLost(Entity<CrocusEvacSirenComponent> ent, ref EntityTerminatingEvent args)
    {
        if (TryComp<CrocusCivilianComponent>(ent.Comp.Rule, out var civilians) && civilians.ShelterSiren == ent.Owner &&
            civilians.PoweredSince != null && _ticker.RunLevel == GameRunLevel.InRound)
        {
            civilians.PoweredSince = null;
            UpdateRelief(ent.Comp.Rule, civilians);
        }
    }

    private void OnActivate(Entity<CrocusEvacSirenComponent> ent, ref ActivateInWorldEvent args)
    {
        if (args.Handled || !args.Complex || !HasComp<ActiveGameRuleComponent>(ent.Comp.Rule) ||
            !TryComp<CrocusCivilianComponent>(ent.Comp.Rule, out var civilians))
            return;

        args.Handled = true;
        if (ent.Comp.Sounded)
        {
            _popup.PopupEntity(Loc.GetString("crocus-civilian-sounded"), ent, args.User);
            return;
        }

        if (!Comp<ApcPowerReceiverComponent>(ent).Powered)
        {
            _popup.PopupEntity(Loc.GetString("crocus-civilian-no-power"), ent, args.User);
            return;
        }

        ent.Comp.Sounded = true;
        civilians.SirensSounded++;
        civilians.ShelterSounded |= ent.Owner == civilians.ShelterSiren;
        UpdateRelief(ent.Comp.Rule, civilians);
        _appearance.SetData(ent, SwitchVisuals.Visuals, true);
        _audio.PlayPvs(ent.Comp.Sound, ent);
    }

    private void OnStrapAttempt(Entity<CrocusTriageComponent> ent, ref StrapAttemptEvent args)
    {
        ent.Comp.Rescuer = args.User;
    }

    private void OnStrapped(Entity<CrocusTriageComponent> ent, ref StrappedEvent args)
    {
        var patient = args.Buckle.Owner;
        var rescuer = ent.Comp.Rescuer;
        ent.Comp.Rescuer = null;
        if (rescuer is not { } user || user == patient || !HasComp<ActiveGameRuleComponent>(ent.Comp.Rule) ||
            !TryComp<CrocusCivilianComponent>(ent.Comp.Rule, out var civilians))
            return;

        var site = _prototypes.Index(civilians.Site);
        var bed = Transform(ent);
        if (!bed.Anchored || bed.ParentUid != civilians.Map || bed.LocalPosition != site.Triage ||
            !IsCivilian(user, site) || !_minds.TryGetMind(patient, out var mind, out var player) ||
            player.OriginalOwnerUserId == null || (!_mob.IsAlive(patient) && !_mob.IsCritical(patient)) ||
            !TryComp<DamageableComponent>(patient, out var damage) || damage.TotalDamage < site.MinimumDamage ||
            !civilians.Patients.Add(mind))
            return;

        UpdateRelief(ent.Comp.Rule, civilians);
        _popup.PopupEntity(Loc.GetString("crocus-civilian-admitted"), ent, user);
    }

    private string ShelterStatus(CrocusCivilianComponent civilians, CrocusCivilianSitePrototype site)
    {
        if (!civilians.Restored)
            return Loc.GetString("crocus-civilian-offline");

        if (civilians.PoweredSince is not { } start || !Exists(civilians.ShelterSiren))
            return Loc.GetString("crocus-civilian-outage");

        return Loc.GetString(_timing.CurTime - start >= site.KeepPowered
            ? "crocus-civilian-operational"
            : "crocus-civilian-powered");
    }

    public void WatchRelief(EntityUid rule, EntityUid viewer)
    {
        if (TryComp<CrocusCivilianComponent>(rule, out var civilians) && civilians.Map != null &&
            IsCivilian(viewer, _prototypes.Index(civilians.Site)) && civilians.Viewers.Add(viewer))
            RaiseNetworkEvent(ReliefUpdate(rule, civilians), viewer);
    }

    private void UpdateRelief(EntityUid rule, CrocusCivilianComponent civilians)
    {
        if (civilians.Viewers.Count == 0)
            return;

        var update = ReliefUpdate(rule, civilians);
        var site = _prototypes.Index(civilians.Site);
        foreach (var viewer in civilians.Viewers)
        {
            if (IsCivilian(viewer, site))
                RaiseNetworkEvent(update, viewer);
        }
    }

    private CrocusReliefUpdate ReliefUpdate(EntityUid rule, CrocusCivilianComponent civilians) => new()
    {
        Site = civilians.Site,
        Ground = GetNetEntity(civilians.Map!.Value),
        Ceasefire = _ticker.RoundStartTimeSpan + Comp<CrocusOperationsComponent>(rule).RoundDuration,
        PoweredSince = civilians.PoweredSince,
        Restored = civilians.Restored,
        ShelterSounded = civilians.ShelterSounded,
        Sirens = civilians.SirensSounded,
        Patients = civilians.Patients.Count,
    };

    public void AppendReport(EntityUid rule, RoundEndTextAppendEvent args)
    {
        if (!TryComp<CrocusCivilianComponent>(rule, out var civilians) || civilians.Map == null)
            return;

        var site = _prototypes.Index(civilians.Site);
        var evacuated = 0;
        var minds = AllEntityQuery<MindComponent>();
        while (minds.MoveNext(out var id, out var mind))
        {
            if (mind.OwnedEntity is { } mob && _mob.IsAlive(mob) && Transform(mob).MapUid == civilians.Map &&
                site.Shelter.Contains(_transform.GetWorldPosition(mob)) && _jobs.MindHasJobWithId(id, site.Job))
                evacuated++;
        }

        args.AddLine(string.Empty);
        args.AddLine(Loc.GetString("crocus-civilian-report", ("power", ShelterStatus(civilians, site)),
            ("sirens", civilians.SirensSounded), ("patients", civilians.Patients.Count), ("evacuated", evacuated)));
    }
}
