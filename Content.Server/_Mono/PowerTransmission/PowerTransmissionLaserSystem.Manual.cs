using System.Numerics;
using Content.Shared._Mono.PowerTransmission;
using Content.Shared._ES.Sparks;
using Content.Shared.Emag.Systems;
using Content.Shared.Examine;
using Robust.Shared.Map;
using Robust.Shared.Random;

namespace Content.Server._Mono.PowerTransmission;

public sealed partial class PowerTransmissionLaserSystem
{
    [Dependency] private EmagSystem _emag = default!;

    [Dependency] private ESSparksSystem _sparks = default!;
    [Dependency] private IRobustRandom _random = default!;

    private void OnExamined(Entity<PowerTransmissionLaserComponent> ent, ref ExaminedEvent args)
    {
        if (_emag.CheckFlag(ent, EmagType.Interaction))
            args.PushMarkup(Loc.GetString("ptl-examine-emagged"));
    }

    private void OnEmag(Entity<PowerTransmissionLaserComponent> ent, ref GotEmaggedEvent args)
    {
        if (!_emag.CompareFlag(args.Type, EmagType.Interaction) || _emag.CheckFlag(ent, EmagType.Interaction))
            return;

        args.Handled = true;
        Unpair(ent);
        for (var i = 0; i < 32; i++)
        {
            var offset = i < 20
                ? _random.NextVector2(0.4f, 1.9f)
                : _random.NextVector2Box(-0.78f, 1.04f, 0.78f, PowerTransmissionBeamComponent.Muzzle);
            _sparks.DoSparks(new EntityCoordinates(ent.Owner, offset), 1, user: args.UserUid, ignored: ent.Owner);
        }
    }

    private void OnFire(Entity<PowerTransmissionConsoleComponent> console, ref FirePowerLaserMessage args)
    {
        var panel = Transform(console);
        if (panel.MapUid is not { } map || !TryLocalLaser(panel, args.Source, out var source) ||
            !_emag.CheckFlag(source, EmagType.Interaction) || source.Comp.Partner != null || source.Comp.Beam != null ||
            !float.IsFinite(args.Watts) || args.Watts <= 0f || args.Watts > source.Comp.PowerLimit ||
            !HasAnchor(panel.GridUid) || !TryEndpoint(source, out _))
            return;

        var xform = Transform(source);
        if (source.Comp.Blocked || source.Comp.Velocity != 0f ||
            source.Comp.Bearing is { } bearing && !xform.LocalRotation.EqualsApprox(bearing))
            return;

        var (start, rotation) = _transform.GetWorldPositionRotation(xform);
        var end = start + rotation.RotateVec(Vector2.UnitY) * (PowerTransmissionBeamComponent.Muzzle + source.Comp.Optics.Propagation().Range(args.Watts));
        if (TraceShields(source, EntityUid.Invalid, start, end))
        {
            source.Comp.ShieldBlocked = true;
            Refresh(console, panel);
            return;
        }

        var beam = SpawnBeam(map, start, end, args.Source, NetEntity.Invalid);
        beam.Comp.Source = source;
        beam.Comp.Console = console;
        beam.Comp.RequestedWatts = args.Watts;
        beam.Comp.StartedAt += TimeSpan.FromSeconds(0.2);
        source.Comp.ShieldBlocked = false;
        source.Comp.Beam = beam.Owner;
        Refresh(console, panel);
    }

    private bool ManualReady(PowerTransmissionBeamComponent beam, EntityUid? map)
    {
        if (!_emag.CheckFlag(beam.Source, EmagType.Interaction) ||
            !TryComp<TransformComponent>(beam.Console, out var panel) || panel.MapUid != map ||
            !TryLocalLaser(panel, beam.StartEmitter, out var source) || !HasAnchor(panel.GridUid) ||
            source.Comp.Blocked || source.Comp.Velocity != 0f || beam.RequestedWatts > source.Comp.PowerLimit ||
            !TryEndpoint(source, out _))
            return false;

        var (position, rotation) = _transform.GetWorldPositionRotation(source.Owner);
        return position == beam.Start && Vector2.Dot(rotation.RotateVec(Vector2.UnitY), Vector2.Normalize(beam.End - beam.Start)) > 0.99999f;
    }
}
