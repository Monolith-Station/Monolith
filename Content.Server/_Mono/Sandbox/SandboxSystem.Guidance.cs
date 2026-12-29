using System.Numerics;
using Content.Server._Mono.Projectiles.TargetSeeking;
using Content.Shared._Mono.Projectiles;
using Content.Shared._Mono.Sandbox;
using Content.Shared.Audio;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Random;
using Robust.Shared.Spawners;

namespace Content.Server._Mono.Sandbox;

public sealed partial class SandboxSystem
{
    [Dependency] private SharedAmbientSoundSystem _sound = default!;
    [Dependency] private SharedPointLightSystem _light = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private PhysicsSystem _physics = default!;
    [Dependency] private TargetSeekingSystem _seeking = default!;
    [Dependency] private IRobustRandom _random = default!;

    private void OnThreat(Entity<SandboxMissileComponent> ent, ref EntityStartedBeingSeekedTargetEvent args)
    {
        if (args.Seeker.Comp1.Tag?.Id == "AMMTarget" && ent.Comp.Countermeasures > 0)
            ent.Comp.Threat = true;
    }

    private void OnShutdown(Entity<SandboxMissileComponent> ent, ref ComponentShutdown args)
    {
        if (ent.Comp.Flight is not { } flight)
            return;
        RemoveMember(flight, ent.Owner, ent.Comp);
        if (TryComp<SandboxPlannerComponent>(flight.Console, out var planner))
            planner.Missiles.Remove(ent.Owner);
    }

    private void RemoveMember(SandboxFlight flight, EntityUid uid, SandboxMissileComponent missile)
    {
        flight.Members.Remove(uid);
        flight.Load -= missile.Load;
        if (flight.Members.Count == 0)
            _missions.Remove(flight);
        for (var i = 0; i < flight.Members.Count; i++)
        {
            if (TryComp<SandboxMissileComponent>(flight.Members[i], out var member))
                member.Slot = i;
        }
    }

    private void Hold(EntityUid uid, SandboxMissileComponent missile, bool hold)
    {
        if (missile.Holding == hold)
            return;
        missile.Holding = hold;
        _sound.SetAmbience(uid, !hold);
        _light.SetEnabled(uid, !hold);
        _appearance.SetData(uid, SandboxVisuals.Running, !hold);
        if (hold)
        {
            missile.Phase = SandboxPhase.Hold;
            missile.FlareUntil = TimeSpan.Zero;
            missile.Tracking = false;
            _physics.SetLinearVelocity(uid, Vector2.Zero);
            _physics.SetAngularVelocity(uid, 0f);
            if (TryComp<TimedDespawnComponent>(uid, out var timer))
            {
                missile.Despawn = timer.Lifetime;
                RemComp<TimedDespawnComponent>(uid);
            }
            if (TryComp<TargetSeekingComponent>(uid, out var seeker))
                _seeking.SetSeekerTarget((uid, seeker), null);
        }
        else
        {
            if (missile.Despawn is { } remaining)
                EnsureComp<TimedDespawnComponent>(uid).Lifetime = remaining;
            missile.Despawn = null;
            missile.Phase = SandboxPhase.Cruise;
        }
    }

    public Vector2 Guide(EntityUid uid, SandboxMissileComponent missile, Vector2 position, Vector2 aim,
        TargetGuidedComponent guided, MapId map)
    {
        var flight = missile.Flight;
        var time = guided.CurrentLifetime;
        if (flight != null)
        {
            if (flight.Offline || flight.Map != map)
            {
                missile.Phase = SandboxPhase.Inertial;
                return position + _xform.GetWorldRotation(uid).ToWorldVec();
            }
            if ((missile.Threat || missile.BurstLeft > 0) && missile.Countermeasures > 0 && time >= missile.NextDecoy)
                Dispense(uid, missile, position, map, time);
            var plan = flight.Plan;
            aim = flight.Aim;
            if (!missile.Released)
            {
                while (missile.Waypoint < plan.Route.Length &&
                       Vector2.Distance(position, plan.Route[missile.Waypoint]) <= missile.WaypointRadius)
                    missile.Waypoint++;
                if (missile.Waypoint < plan.Route.Length)
                {
                    missile.Phase = SandboxPhase.Route;
                    return Formation(missile, flight, position, plan.Route[missile.Waypoint]);
                }
                if (plan.Loiter)
                {
                    missile.Phase = SandboxPhase.Orbit;
                    var center = plan.Route.Length == 0 ? aim : plan.Route[^1];
                    var radial = position - center;
                    if (radial.LengthSquared() < 1f)
                        radial = Vector2.UnitX;
                    radial = Vector2.Normalize(radial);
                    var tangent = new Vector2(-radial.Y, radial.X);
                    return center + (radial + tangent * 0.5f) * (missile.OrbitRadius + missile.Slot * missile.Spacing);
                }
            }
            if (missile.Assigned is { } assigned && missile.Target == null && !flight.Excluded.Contains(assigned))
                aim = missile.LastPoint;
            if (missile.Mode != SandboxMode.Cursor && missile.Target != null)
            {
                var elapsed = (float)(_timing.CurTime - missile.LastSeen).TotalSeconds;
                var point = missile.LastPoint + missile.LastVelocity * elapsed;
                var speed = MathF.Max(guided.CurrentSpeed, 1f);
                var (lead, _) = Sensors.RadarLockSystem.ComputeMissileLeadPoint(position,
                    _xform.GetWorldRotation(uid).ToWorldVec() * speed, point, missile.LastVelocity, speed);
                aim = lead;
                if (!flight.Split && missile.Tracking && flight.Rally is { } center)
                {
                    var threshold = missile.TerminalRange * missile.TerminalRange;
                    if (Vector2.DistanceSquared(position, center) <= threshold || Vector2.DistanceSquared(position, aim) <= threshold)
                        flight.Split = true;
                    else
                        aim = center;
                }
            }
        }

        var direction = aim - position;
        var range = direction.Length();
        var terminal = range < missile.TerminalRange;
        missile.Phase = terminal ? SandboxPhase.Terminal :
            missile.Target != null && !missile.Tracking ? SandboxPhase.Inertial : SandboxPhase.Cruise;
        if (flight != null && missile.Countermeasures > 0 && terminal && time >= missile.NextDecoy)
            Dispense(uid, missile, position, map, time);
        if (!terminal)
            return flight == null ? aim : Formation(missile, flight, position, aim);
        if (range < 0.01f)
            return aim;
        var side = new Vector2(-direction.Y, direction.X) / range;
        if (flight != null && missile.Mode != SandboxMode.Cursor && missile.Target != null)
            aim += side * missile.Spread;
        if (range <= missile.StraightRange || flight?.Plan.Weave == false)
            return aim;
        missile.Phase = SandboxPhase.Weave;
        var angle = missile.WeaveAngle * MathF.PI / 180f;
        var wave = MathF.Sin(MathF.Tau * time / missile.WeavePeriod + missile.Slot * MathF.PI);
        return aim + side * (MathF.Tan(angle) * wave * (range - missile.StraightRange));
    }

    private static Vector2 Formation(SandboxMissileComponent missile, SandboxFlight flight, Vector2 position, Vector2 aim)
    {
        if (flight.Members.Count < 2)
            return aim;
        var delta = aim - position;
        if (delta.LengthSquared() < 1f)
            return aim;
        var side = Vector2.Normalize(new Vector2(-delta.Y, delta.X));
        var spacing = MathF.Min(missile.Spacing, missile.WaypointRadius * 1.4f / (flight.Members.Count - 1));
        var offset = (missile.Slot - (flight.Members.Count - 1) * 0.5f) * spacing;
        return aim + side * offset;
    }

    private void Dispense(EntityUid uid, SandboxMissileComponent missile, Vector2 position, MapId map, float time)
    {
        missile.Threat = false;
        missile.Countermeasures--;
        if (missile.BurstLeft == 0)
            missile.BurstLeft = missile.DecoyBurst;
        missile.NextDecoy = time + (missile.BurstLeft > 0 && --missile.BurstLeft == 0
            ? missile.DecoyCooldown : missile.DecoyInterval);
        var direction = _xform.GetWorldRotation(uid).ToWorldVec();
        var side = new Vector2(-direction.Y, direction.X) * (missile.Countermeasures % 2 == 0 ? 1 : -1);
        var decoy = Spawn(missile.Decoy, new MapCoordinates(position, map));
        if (missile.Flight is { } flight)
            missile.FlareUntil = _timing.CurTime + flight.Refresh * 2;
        _physics.SetLinearVelocity(decoy, side * missile.DecoySpeed);
        var diverted = 0;
        var seekers = EntityQueryEnumerator<TargetSeekingComponent, TransformComponent>();
        while (seekers.MoveNext(out var seeker, out var comp, out var xform))
        {
            if (comp.CurrentTarget != uid || comp.Tag?.Id != "AMMTarget" || xform.MapID != map ||
                Vector2.Distance(_xform.GetWorldPosition(xform), position) > missile.DecoyCaptureRange ||
                !_random.Prob(missile.DecoyChance))
                continue;
            _seeking.SetSeekerTarget((seeker, comp), decoy, xform);
            if (missile.DecoyLimit > 0 && ++diverted >= missile.DecoyLimit)
                break;
        }
    }
}
