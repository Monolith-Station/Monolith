using System.Numerics;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Power.NodeGroups;
using Content.Shared._Mono.PowerTransmission;

namespace Content.Server._Mono.PowerTransmission;

public sealed partial class PowerTransmissionLaserSystem
{
    private readonly Dictionary<PowerNet, float> _balances = new();

    private void OnPowerSync(NetworkBatteryPreSync ev)
    {
        _balances.Clear();
        var terminals = EntityQueryEnumerator<PowerTransmissionLaserComponent, PowerConsumerComponent, PowerSupplierComponent>();
        while (terminals.MoveNext(out _, out var input, out var output))
        {
            input.DrawRate = 0;
            output.MaxSupply = 0;
        }

        var beams = EntityQueryEnumerator<PowerTransmissionBeamComponent>();
        while (beams.MoveNext(out var beam))
        {
            if (beam.CutAt != null || !beam.ChargedAt(Timing.CurTime) || !TryEndpoint(beam.Source, out var a))
                continue;

            if (beam.Manual)
            {
                _balances[a.Net] = Balance(a.Net) - beam.RequestedWatts;
                a.Input.DrawRate = beam.RequestedWatts;
                continue;
            }

            if (!TryEndpoint(beam.Receiver, out var b) || a.Net == b.Net)
                continue;

            var left = Balance(a.Net);
            var right = Balance(b.Net);
            if (left < right)
            {
                (a, b) = (b, a);
                (left, right) = (right, left);
            }
            if (left <= 0 || right >= 0)
                continue;

            var distance = Vector2.Distance(beam.Start, beam.End);
            var propagation = a.Laser.Optics.Propagation(b.Laser.Optics);
            var limit = Math.Min(a.Laser.PowerLimit, b.Laser.PowerLimit);
            var draw = Math.Min(Math.Min(left, limit), propagation.Required(-right, distance));
            var delivered = propagation.Remaining(draw, distance);
            if (delivered <= 0f)
                continue;

            // Pow3r solves the nets independently. Only watts paid for on the last solve can be offered now.
            a.Input.DrawRate = draw;
            _balances[a.Net] = left - draw;
            var transmitted = 1f - beam.ShieldLoss;
            b.Output.MaxSupply = propagation.Remaining(Math.Min(a.Input.ReceivedPower, draw), distance) * transmitted;
            _balances[b.Net] = Math.Min(0f, right + delivered * transmitted);
        }
    }

    private void OnPowerSolved(NetworkBatteryPostSync ev)
    {
        var beams = EntityQueryEnumerator<PowerTransmissionBeamComponent>();
        while (beams.MoveNext(out var uid, out var beam))
        {
            if (beam.CutAt != null || !beam.ChargedAt(Timing.CurTime))
                continue;

            var forward = CompOrNull<PowerConsumerComponent>(beam.Source)?.ReceivedPower ?? 0f;
            var reverse = CompOrNull<PowerConsumerComponent>(beam.Receiver)?.ReceivedPower ?? 0f;
            var watts = forward - reverse;
            if (beam.Manual && watts <= 0f)
            {
                StopBeam(uid);
                continue;
            }
            if (!TryComp<PowerTransmissionLaserComponent>(watts < 0f ? beam.Receiver : beam.Source, out var sender))
                continue;
            var receiver = watts < 0f ? beam.Source : beam.Receiver;
            var propagation = sender.Optics.Propagation(CompOrNull<PowerTransmissionLaserComponent>(receiver)?.Optics);
            if (beam.FlowWatts == watts && beam.Propagation == propagation)
                continue;

            beam.Propagation = propagation;
            if (beam.Manual)
            {
                var range = PowerTransmissionBeamComponent.Muzzle + propagation.Range(watts);
                beam.End = beam.Start + Vector2.Normalize(beam.End - beam.Start) * range;
            }
            beam.FlowWatts = watts;
            Dirty(uid, beam);
        }
    }

    private readonly record struct Endpoint(PowerTransmissionLaserComponent Laser, PowerConsumerComponent Input,
        PowerSupplierComponent Output, PowerNet Net);

    private bool TryEndpoint(EntityUid uid, out Endpoint endpoint)
    {
        endpoint = default;
        if (!TryComp<PowerTransmissionLaserComponent>(uid, out var laser) ||
            !TryComp<PowerConsumerComponent>(uid, out var input) || input.Net is not PowerNet { IsConnectedNetwork: true } net ||
            !TryComp<PowerSupplierComponent>(uid, out var output) || output.Net != net ||
            input.NetworkLoad.Paused || output.NetworkSupply.Paused)
            return false;

        endpoint = new Endpoint(laser, input, output, net);
        return true;
    }

    private float Balance(PowerNet net)
    {
        if (_balances.TryGetValue(net, out var balance))
            return balance;

        foreach (var supplier in net.Suppliers)
            if (supplier.Enabled && !supplier.NetworkSupply.Paused)
                balance += supplier.MaxSupply;
        foreach (var consumer in net.Consumers)
            if (consumer.NetworkLoad.Enabled && !consumer.NetworkLoad.Paused)
                balance -= consumer.DrawRate;
        foreach (var charger in net.Chargers)
            if (TryComp<PowerNetworkBatteryComponent>(charger.Owner, out var battery) &&
                battery.NetworkBattery is { Enabled: true, CanCharge: true, Paused: false })
                balance -= battery.NetworkBattery.DesiredPower;
        foreach (var discharger in net.Dischargers)
            if (TryComp<PowerNetworkBatteryComponent>(discharger.Owner, out var battery) &&
                battery.NetworkBattery is { Enabled: true, CanDischarge: true, Paused: false, CurrentStorage: > 0 })
                balance += battery.MaxSupply;

        return _balances[net] = balance;
    }

    private void ResetPower(EntityUid uid)
    {
        if (TryComp<PowerConsumerComponent>(uid, out var input))
            input.DrawRate = 0;
        if (TryComp<PowerSupplierComponent>(uid, out var output))
            output.MaxSupply = 0;
    }
}
