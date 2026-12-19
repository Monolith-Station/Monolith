using System.Linq;
using System.Numerics;
using Content.Server._NF.Shuttles.Components;
using Content.Server.Power.Components;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.PowerTransmission;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Server._Mono.PowerTransmission;

public sealed partial class PowerTransmissionLaserSystem
{
    private bool TryLocalLaser(TransformComponent panel, NetEntity id, out Entity<PowerTransmissionLaserComponent> local)
    {
        local = default;
        if (!panel.Anchored || panel.GridUid == null || !TryGetEntity(id, out var uid) ||
            !TryComp<PowerTransmissionLaserComponent>(uid, out var laser) ||
            !TryComp<TransformComponent>(uid, out var source) || !source.Anchored || source.GridUid != panel.GridUid)
            return false;

        local = (uid.Value, laser);
        return true;
    }

    private bool HasAnchor(EntityUid? grid)
    {
        if (HasComp<MapComponent>(grid))
            return true;

        if (!TryComp<PhysicsComponent>(grid, out var body) || body.BodyType != BodyType.Static)
            return false;
        if (HasComp<ForceAnchorComponent>(grid) ||
            HasComp<ForceAnchorPostFTLComponent>(grid) && HasComp<PreventGridAnchorChangesComponent>(grid))
            return true;

        var anchors = EntityQueryEnumerator<StationAnchorComponent, TransformComponent>();
        while (anchors.MoveNext(out var uid, out var anchor, out var xform))
        {
            if (xform.GridUid == grid && xform.Anchored && anchor.SwitchedOn &&
                (!TryComp<PowerChargeComponent>(uid, out var charge) || charge.Active))
                return true;
        }
        return false;
    }

    private bool Aligned(EntityUid partner, TransformComponent source, Vector2 position, Angle rotation) =>
        Facing(partner, source, position, rotation) is { } facing && source.LocalRotation.EqualsApprox(facing);

    private bool Ready(EntityUid uid, EntityUid partner, out Vector2 position)
    {
        position = default;
        if (!TryComp<PowerTransmissionLaserComponent>(uid, out var laser) || laser.Partner != partner ||
            laser.Blocked || laser.Velocity != 0f || !TryComp<TransformComponent>(uid, out var xform) ||
            !xform.Anchored || !HasAnchor(xform.GridUid))
            return false;

        (position, var rotation) = _transform.GetWorldPositionRotation(xform);
        return Aligned(partner, xform, position, rotation);
    }

    private void OnSetBeam(Entity<PowerTransmissionConsoleComponent> console, ref SetPowerBeamMessage args)
    {
        var panel = Transform(console);
        if (!TryLocalLaser(panel, args.Source, out var source) || !TryGetEntity(args.Partner, out var peer) ||
            source.Comp.Partner != peer)
            return;

        if (args.Enabled)
            StartBeam(source, peer.Value);
        else if (source.Comp.Beam is { } beam)
            StopBeam(beam);
        Refresh(console, panel);
    }

    internal bool StartBeam(Entity<PowerTransmissionLaserComponent> source, EntityUid peer)
    {
        if (source.Comp.Beam != null || !Ready(source, peer, out var start) || !Ready(peer, source, out var end) ||
            Transform(source).MapUid is not { } map)
            return false;

        var receiver = Comp<PowerTransmissionLaserComponent>(peer);
        if (receiver.Beam != null)
            return false;

        source.Comp.ShieldBlocked = receiver.ShieldBlocked = TraceShields(source, peer, start, end);
        if (source.Comp.ShieldBlocked)
        {
            source.Comp.AutoStart = true;
            return false;
        }

        var beam = SpawnBeam(map, start, end, GetNetEntity(source.Owner), GetNetEntity(peer));
        // Automatic lock has no predicted UI action. Replicate the beam before its fade begins.
        if (source.Comp.AutoStart)
            beam.Comp.StartedAt += TimeSpan.FromSeconds(0.2);
        beam.Comp.Source = source;
        beam.Comp.Receiver = peer;
        source.Comp.Beam = receiver.Beam = beam.Owner;
        source.Comp.AutoStart = receiver.AutoStart = false;
        return true;
    }

    private void UpdateBeams()
    {
        var query = EntityQueryEnumerator<PowerTransmissionBeamComponent>();
        while (query.MoveNext(out var uid, out var beam))
        {
            if (beam.CutAt is { } cut)
            {
                if ((Timing.CurTime - cut).TotalSeconds >= PowerTransmissionBeamComponent.CutSeconds)
                    QueueDel(uid);
                continue;
            }

            if (EntityManager.IsQueuedForDeletion(uid))
                continue;

            var xform = Transform(uid);
            if (beam.Manual ? !ManualReady(beam, xform.MapUid) :
                !Ready(beam.Source, beam.Receiver, out var start) || !Ready(beam.Receiver, beam.Source, out var end) ||
                Transform(beam.Source).MapID != xform.MapID || start != beam.Start || end != beam.End)
            {
                StopBeam(uid);
                continue;
            }

            var blocked = TraceShields(beam.Source, beam.Receiver, beam.Start, beam.End, beam.FlowWatts < 0f);
            if (beam.ShieldMasks.Length != _masks.Count || _masks.Count > 0 && !beam.ShieldMasks.SequenceEqual(_masks))
            {
                beam.ShieldMasks = _masks.ToArray();
                Dirty(uid, beam);
            }

            if (!beam.ChargedAt(Timing.CurTime))
            {
                if (blocked)
                {
                    StopBeam(uid);
                    var source = Comp<PowerTransmissionLaserComponent>(beam.Source);
                    source.ShieldBlocked = true;
                    source.AutoStart = !beam.Manual;
                }
                continue;
            }

            var absorbed = 0f;
            for (var i = 0; i < _masks.Count; i++)
            {
                AbsorbBeam(uid, beam, _hits[i], _masks[i].Blocked - absorbed);
                absorbed = _masks[i].Blocked;
            }
            DamageBeam(beam, xform.MapID);
        }
    }

    private void StopBeam(EntityUid uid)
    {
        if (!TryComp<PowerTransmissionBeamComponent>(uid, out var beam) || beam.CutAt != null)
            return;
        ResetPower(beam.Source);
        ResetPower(beam.Receiver);
        if (TryComp<PowerTransmissionLaserComponent>(beam.Source, out var source) && source.Beam == uid)
            source.Beam = null;
        if (TryComp<PowerTransmissionLaserComponent>(beam.Receiver, out var receiver) && receiver.Beam == uid)
            receiver.Beam = null;
        if (beam.ChargedAt(Timing.CurTime))
            CutBeam((uid, beam));
        else
            QueueDel(uid);
    }
}
