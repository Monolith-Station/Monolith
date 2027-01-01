using Content.Server.GameTicking;
using Content.Shared._Mono.Crocus;
using Content.Shared._RMC14.Vendors;
using Content.Shared.Damage;
using Content.Shared.Explosion.Components;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Projectiles;
using Content.Shared.Tag;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Content.Shared.Weapons.Hitscan.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;

namespace Content.Server._Mono.Crocus;

public sealed partial class CrocusStatisticsSystem : EntitySystem
{
    [Dependency] private TagSystem _tags = default!;

    private CrocusStatisticsComponent? _active;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<CrocusStatisticsComponent, GameRuleStartedEvent>(OnStarted);
        SubscribeLocalEvent<CrocusStatisticsComponent, GameRuleEndedEvent>(OnEnded);
        SubscribeLocalEvent<CrocusStatisticsComponent, ComponentShutdown>(OnEnded);
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnSpawn);
        SubscribeLocalEvent<CrocusDeploymentComponent, RMCAutomatedVendedUserEvent>(OnVend);
        SubscribeLocalEvent<CrocusDeploymentComponent, DamageChangedEvent>(OnDamage, before: [typeof(MobThresholdSystem)]);
        SubscribeLocalEvent<CrocusDeploymentComponent, MobStateChangedEvent>(OnStateChanged);
        SubscribeLocalEvent<CrocusDeploymentComponent, SelfBeforeGunShotEvent>(OnBeforeShot);
        SubscribeLocalEvent<CrocusFirearmComponent, AmmoShotEvent>(OnShot);
        SubscribeLocalEvent<CartridgeAmmoComponent, AmmoShotEvent>(OnCartridgeFired);
        SubscribeLocalEvent<HitscanAmmoComponent, HitscanTraceEvent>(OnHitscan, before: [typeof(HitscanBasicRaycastSystem)]);
        SubscribeLocalEvent<ActiveTimerTriggerComponent, ThrownEvent>(OnThrown);
    }

    private void OnStarted(Entity<CrocusStatisticsComponent> ent, ref GameRuleStartedEvent args)
    {
        _active = ent.Comp;
    }

    private void OnEnded<T>(Entity<CrocusStatisticsComponent> ent, ref T args)
    {
        if (_active == ent.Comp)
            _active = null;
    }

    private void OnSpawn(PlayerSpawnCompleteEvent args)
    {
        if (_active == null)
            return;

        var team = args.JobId switch
        {
            "TsfInfantry" => _active.Tsf,
            "PdvInfantry" => _active.Pdv,
            _ => null,
        };
        if (team == null || HasComp<CrocusDeploymentComponent>(args.Mob))
            return;

        var deployment = AddComp<CrocusDeploymentComponent>(args.Mob);
        deployment.Team = team;
        deployment.VendorBalance = Balance(args.Mob);
        team.Deployments++;
    }

    private int Balance(EntityUid uid) =>
        CompOrNull<CMVendorUserComponent>(uid)?.ExtraPoints?.GetValueOrDefault("CrocusPoints") ?? 0;

    private void OnVend(Entity<CrocusDeploymentComponent> ent, ref RMCAutomatedVendedUserEvent args)
    {
        if (_active == null)
            return;

        var balance = Balance(ent.Owner);
        ent.Comp.Team.PointsSpent += Math.Max(0, ent.Comp.VendorBalance - balance);
        ent.Comp.VendorBalance = balance;
    }

    private CrocusTeamTotals? TeamOf(EntityUid? uid) => CompOrNull<CrocusDeploymentComponent>(uid)?.Team;

    private CrocusTeamTotals? DamageSource(EntityUid uid)
    {
        if (TeamOf(uid) is { } team)
            return team;

        if (TryComp<ProjectileComponent>(uid, out var projectile))
            return TeamOf(projectile.Shooter);

        return HasComp<GunComponent>(uid) ? TeamOf(Transform(uid).ParentUid) : null;
    }

    private void OnDamage(Entity<CrocusDeploymentComponent> ent, ref DamageChangedEvent args)
    {
        if (_active == null)
            return;

        if (args.Damageable.TotalDamage == 0)
            ent.Comp.WoundSource = null;

        if (!args.DamageIncreased || args.DamageDelta == null)
            return;

        if (args.Origin is { } source)
        {
            ent.Comp.WoundSource = DamageSource(source);
            return;
        }

        foreach (var (type, amount) in args.DamageDelta.DamageDict)
        {
            if (amount <= 0 || type.Id == "Bloodloss" ||
                type.Id == "Asphyxiation" && CompOrNull<MobStateComponent>(ent)?.CurrentState == MobState.Critical)
                continue;

            ent.Comp.WoundSource = null;
            break;
        }
    }

    private void OnStateChanged(Entity<CrocusDeploymentComponent> ent, ref MobStateChangedEvent args)
    {
        if (_active == null)
            return;

        if (args.OldMobState == MobState.Dead && args.NewMobState is MobState.Alive or MobState.Critical)
            ent.Comp.Team.Revivals++;

        if (args.NewMobState == MobState.Dead && args.OldMobState is MobState.Alive or MobState.Critical)
        {
            var killer = args.Origin is { } source
                ? DamageSource(source)
                : args.OldMobState == MobState.Critical ? ent.Comp.WoundSource : null;
            if (killer != null && killer != ent.Comp.Team)
                killer.Kills++;
        }

        if (args.NewMobState != MobState.Critical || args.OldMobState == MobState.Dead)
            ent.Comp.WoundSource = null;
    }

    private void OnBeforeShot(Entity<CrocusDeploymentComponent> ent, ref SelfBeforeGunShotEvent args)
    {
        if (_active != null && !args.Cancelled)
            EnsureComp<CrocusFirearmComponent>(args.Gun.Owner);
    }

    private void OnShot(Entity<CrocusFirearmComponent> gun, ref AmmoShotEvent args)
    {
        if (_active == null)
            return;

        foreach (var round in args.FiredProjectiles)
        {
            if (TryComp<ProjectileComponent>(round, out var projectile))
            {
                if (projectile.SpreadSource is { } first && first != round)
                    continue;

                if (TeamOf(projectile.Shooter) is { } team)
                    team.Shots++;
            }
            else if (TryComp<ThrownItemComponent>(round, out var thrown) && TeamOf(thrown.Thrower) is { } thrower)
                thrower.Shots++;
        }
    }

    private void OnCartridgeFired(Entity<CartridgeAmmoComponent> cartridge, ref AmmoShotEvent args)
    {
        if (_active == null || args.FiredProjectiles.Count == 0 || !_tags.HasTag(cartridge, "Cartridge35mmGrenade"))
            return;

        if (TryComp<ProjectileComponent>(args.FiredProjectiles[^1], out var projectile) && TeamOf(projectile.Shooter) is { } team)
            team.Grenades++;
    }

    private void OnHitscan(Entity<HitscanAmmoComponent> ent, ref HitscanTraceEvent args)
    {
        if (_active == null || CompOrNull<HitscanReflectComponent>(ent)?.CurrentReflections > 0)
            return;

        if (TeamOf(args.Shooter) is { } team)
            team.Shots++;
    }

    private void OnThrown(Entity<ActiveTimerTriggerComponent> ent, ref ThrownEvent args)
    {
        if (_active != null && TeamOf(args.User) is { } team && _tags.HasTag(ent, "GrenadeLaunchable") &&
            _active.ThrownGrenades.Add(ent.Owner))
            team.Grenades++;
    }

    public void AppendReport(EntityUid rule, RoundEndTextAppendEvent args)
    {
        if (!TryComp<CrocusStatisticsComponent>(rule, out var stats))
            return;

        args.AddLine(string.Empty);
        args.AddLine(TeamRow(stats.Tsf, "#7ee1ed"));
        args.AddLine(string.Empty);
        args.AddLine(TeamRow(stats.Pdv, "#ffa95b"));
    }

    private string TeamRow(CrocusTeamTotals totals, string color) =>
        Loc.GetString("crocus-stats-row",
            ("team", Loc.GetString(totals.Name)),
            ("color", color),
            ("deployments", totals.Deployments),
            ("kills", totals.Kills),
            ("revivals", totals.Revivals),
            ("shots", totals.Shots),
            ("grenades", totals.Grenades),
            ("points", totals.PointsSpent),
            ("radio", totals.Objectives.GetValueOrDefault(CrocusMission.Radio)),
            ("occupation", totals.Objectives.GetValueOrDefault(CrocusMission.Occupation)),
            ("nanites", totals.Objectives.GetValueOrDefault(CrocusMission.Nanites)),
            ("blackout", totals.Objectives.GetValueOrDefault(CrocusMission.Blackout)),
            ("demolition", totals.Objectives.GetValueOrDefault(CrocusMission.Demolition)));
}
