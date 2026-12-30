using Content.Shared._Mono.Sensors;

namespace Content.Server._Mono.Sensors;

public sealed partial class ShipSensorsSystem
{
    private void PropagateDatalinks()
    {
        foreach (var members in _datalinkByCode.Values)
        {
            members.Clear();
            _linkLists.Push(members);
        }
        _datalinkByCode.Clear();

        foreach (var (uid, sensors) in _observers)
        {
            foreach (var code in sensors.DatalinkCodes)
            {
                if (string.IsNullOrWhiteSpace(code))
                    continue;
                var key = (_gridMapId[uid], NormalizeCode(code));
                if (!_datalinkByCode.TryGetValue(key, out var members))
                    _datalinkByCode[key] = members = _linkLists.TryPop(out var pooled) ? pooled : new();
                members.Add((uid, sensors));
            }
        }

        foreach (var members in _datalinkByCode.Values)
        {
            if (members.Count < 2)
                continue;

            _datalinkUnion.Clear();
            foreach (var (_, sensors) in members)
            {
                foreach (var net in sensors.LocallySensed)
                {
                    var contact = sensors.Contacts[net];
                    if ((contact.Flags & SensorContactFlags.Decoy) != 0)
                        continue;
                    if (_datalinkUnion.TryGetValue(net, out var other))
                        contact.Level = BestLevel(other.Level, contact.Level);
                    _datalinkUnion[net] = contact;
                }
            }

            foreach (var (uid, sensors) in members)
            {
                var self = GetNetEntity(Transform(uid).GridUid ?? uid);
                var position = _gridWorldPos[uid];
                foreach (var (net, contact) in _datalinkUnion)
                {
                    if (net == self || sensors.LocallySensed.Contains(net))
                        continue;

                    var level = contact.Level;
                    if (sensors.Contacts.TryGetValue(net, out var previous) && previous.Flags == SensorContactFlags.Datalink)
                        level = BestLevel(level, previous.Level);

                    sensors.Contacts[net] = contact with
                    {
                        Level = level,
                        Flags = SensorContactFlags.Datalink,
                        Designation = contact.Designation != null && TryGetEntity(net, out var target) &&
                                      _detection.IsIffInRange(target.Value, uid) ? contact.Designation : null,
                        Range = (contact.WorldPosition - position).Length(),
                        LockStrength = 0,
                    };
                }
            }
        }
    }
}
