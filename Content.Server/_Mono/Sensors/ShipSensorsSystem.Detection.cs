using System.Numerics;
using Content.Server._Mono.Detection;
using Content.Shared._Mono.Detection;
using Content.Shared._Mono.Sensors;

namespace Content.Server._Mono.Sensors;

public sealed partial class ShipSensorsSystem
{
    private const float ArsFirmPortion = 0.55f;
    private const float ArsMinRcsFraction = 0.35f;
    private const float ArsOcclusionFloor = 0.02f;
    private const float ArsOcclusionMinDiag = 12f;

    private void UpdateGridSensors(
        EntityUid gridUid,
        GridSensorsComponent sensors,
        TransformComponent xform)
    {
        if (!_gridWorldPos.TryGetValue(gridUid, out var ourPos))
            ourPos = _xform.GetWorldPosition(xform);

        var now = _timing.CurTime;

        if (!_hardwareByGrid.TryGetValue(gridUid, out var hardware))
            hardware = _emptyHardware;

        (sensors.PreviousContacts, sensors.Contacts) = (sensors.Contacts, sensors.PreviousContacts);
        var newContacts = sensors.Contacts;
        newContacts.Clear();
        var locallySensed = sensors.LocallySensed;
        locallySensed.Clear();
        sensors.MinimumWatts.Clear();
        var changedMap = sensors.LastMap != xform.MapID;
        sensors.LastMap = xform.MapID;

        var maxActiveSens = 0f;
        var maxPassiveSens = 0f;
        var maxStandby = 0f;
        var maxIrSens = 0f;
        _chaffArcs.Clear();
        _radarArcs.Clear();
        var omnidirectional = true;
        foreach (var (uid, sens, radar) in hardware)
        {
            omnidirectional &= sens.ArcDegrees >= 360f;
            switch (sens.SensorType)
            {
                case SensorType.ActiveRadar:
                    CacheRadarArcs(uid, radar);
                    if (sens.ActiveMode)
                        maxActiveSens = MathF.Max(maxActiveSens, sens.Sensitivity);
                    else
                        maxStandby = MathF.Max(maxStandby, sens.Sensitivity);
                    break;
                case SensorType.PassiveRadar:
                    maxPassiveSens = MathF.Max(maxPassiveSens, sens.Sensitivity);
                    break;
                case SensorType.Infrared:
                    maxIrSens = MathF.Max(maxIrSens, sens.Sensitivity);
                    break;
            }
        }

        maxPassiveSens = MathF.Max(maxPassiveSens, maxStandby * 0.5f);
        if (sensors.GrantBasicSensors)
        {
            maxPassiveSens = MathF.Max(maxPassiveSens, sensors.BasicPassiveRadarMultiplier);
            maxIrSens = MathF.Max(maxIrSens, sensors.BasicInfraredMultiplier);
        }

        var visualMul = sensors.GrantBasicSensors ? sensors.BasicVisualMultiplier : 0f;

        var maxRange = 0f;
        maxRange = MathF.Max(maxRange, _globalMaxDiagonal * maxActiveSens);
        maxRange = MathF.Max(maxRange, maxPassiveSens * MathF.Sqrt(MathF.Max(_globalMaxEmissions, 0f) / 1000f) * 10f);
        maxRange = MathF.Max(maxRange, MathF.Sqrt(MathF.Max(0f, _globalMaxThermal)) * maxIrSens);
        if (visualMul > 0f)
            maxRange = MathF.Max(maxRange, MathF.Min(3000f, MathF.Max(500f, _globalMaxDiagonal * visualMul * 12f)));
        if (maxIrSens > 0f || maxPassiveSens > 0f || visualMul > 0f)
            maxRange = MathF.Max(maxRange, 500f);

        if (!_gridsByMap.TryGetValue(xform.MapID, out var mapGrids))
            return;

        var uniformSensitivity = omnidirectional && _chaffArcs.Count == 0;
        var maxRangeSquared = maxRange * maxRange;
        foreach (var otherUid in mapGrids)
        {
            if (otherUid == gridUid || otherUid == xform.GridUid || !_gridWorldPos.TryGetValue(otherUid, out var otherPos))
                continue;

            var delta = otherPos - ourPos;
            var squared = delta.LengthSquared();
            if (squared > maxRangeSquared || !_designations.TryGetValue(otherUid, out var designation))
                continue;

            var dist = MathF.Sqrt(squared);
            var passiveSens = maxPassiveSens;
            var irSens = maxIrSens;
            var activeSens = maxActiveSens;
            var locked = maxActiveSens > 0f && _illuminationPairs.Contains((gridUid, otherUid));
            if (!uniformSensitivity || locked)
            {
                if (locked)
                    _fcrCandidates.Clear();
                GetSensitivities(hardware, delta.ToWorldAngle(), out passiveSens, out activeSens, out var standbyActive, out irSens, locked);
                passiveSens = MathF.Max(passiveSens, standbyActive * 0.5f);
                if (sensors.GrantBasicSensors)
                {
                    passiveSens = MathF.Max(passiveSens, sensors.BasicPassiveRadarMultiplier);
                    irSens = MathF.Max(irSens, sensors.BasicInfraredMultiplier);
                }
            }

            _emissionsCache.TryGetValue(otherUid, out var emissions);
            _thermalCache.TryGetValue(otherUid, out var thermalSig);
            if (!_diagonalCache.TryGetValue(otherUid, out var diagonal))
                diagonal = 0f;

            var seenByArsFirm = false;
            var seenByArsWeak = false;
            var activeRange = 0f;
            if (activeSens > 0f)
            {
                activeRange = activeSens * GetAspectRcs(delta, dist, _widthCache[otherUid], _heightCache[otherUid], _gridWorldRot[otherUid]);
                if (dist <= activeRange)
                    activeRange *= GetOcclusionRangeMul(ourPos, otherPos, dist, diagonal, gridUid, otherUid, mapGrids);
                if (activeRange > 0f && dist <= activeRange)
                {
                    if (locked)
                    {
                        foreach (var (radar, sensitivity) in _fcrCandidates)
                        {
                            if (sensitivity <= 0f || dist * activeSens > activeRange * sensitivity)
                                continue;
                            _illuminatingRadars.Add((radar, otherUid));
                            _liveIllumination.Add((gridUid, otherUid));
                        }
                    }
                    if (dist <= activeRange * ArsFirmPortion)
                        seenByArsFirm = true;
                    else
                        seenByArsWeak = true;
                }
            }

            const float visualRangeFloor = 500f;
            const float visualMaxRange = 3000f;
            var visualRange = visualMul > 0f
                ? MathF.Min(visualMaxRange, MathF.Max(visualRangeFloor, diagonal * visualMul * 12f))
                : 0f;

            var irRange = irSens > 0f && thermalSig > 0f
                ? MathF.Sqrt(thermalSig) * irSens
                : 0f;

            var esmRange = passiveSens > 0f && emissions > 0f
                ? passiveSens * MathF.Sqrt(emissions / 1000f) * 10f
                : 0f;

            var seenByEsm = esmRange > 0f && dist <= esmRange;
            var seenByIr = irRange > 0f && dist <= irRange;
            var seenByVisual = visualRange > 0f && dist <= visualRange;

            if (!seenByArsFirm && !seenByArsWeak && !seenByEsm && !seenByIr && !seenByVisual)
                continue;

            if (TryComp<MaximumDetectionRangeComponent>(otherUid, out var maxVisualComp) && dist > maxVisualComp.Range)
                continue;

            var level = DetectionLevel.Undetected;
            if (seenByArsFirm || seenByVisual)
                level = DetectionLevel.Detected;
            else if (seenByArsWeak || seenByIr || seenByEsm)
                level = DetectionLevel.PartialDetected;

            var flags = SensorContactFlags.None;
            if (seenByArsFirm || seenByArsWeak)
                flags |= SensorContactFlags.ActiveRadar;
            if (seenByEsm)
                flags |= SensorContactFlags.PassiveRadar;
            if (seenByVisual)
                flags |= SensorContactFlags.Visual;
            if (seenByIr)
                flags |= SensorContactFlags.Infrared;

            var netOther = GetNetEntity(otherUid);
            if (seenByEsm)
                sensors.MinimumWatts[netOther] = 10f * squared / (passiveSens * passiveSens);
            newContacts[netOther] = new SensorContact
            {
                TargetGrid = netOther,
                WorldPosition = otherPos,
                Range = dist,
                Level = level,
                Flags = flags,
                LastSeen = now,
                Designation = GetTrackDesignation(otherUid, designation),
                LockStrength = (byte)Math.Clamp(
                    (int)MathF.Round((1f - dist / MathF.Max(activeRange, 0.001f)) * 100f),
                    0,
                    100),
            };
            locallySensed.Add(netOther);
        }

        foreach (var (decoyUid, cm, decoyCenter, decoyMap) in _activeDecoys)
        {
            if (decoyMap != xform.MapID)
                continue;

            var toCloud = decoyCenter - ourPos;
            var distCloud = toCloud.Length();
            if (distCloud < 0.01f || distCloud > cm.MaxEffectRange * 1.5f)
                continue;

            var bearingCloud = toCloud.ToWorldAngle();
            GetSensitivities(hardware, bearingCloud, out _, out var activeSens, out _, out _);
            if (activeSens <= 0f)
                continue;

            var decoyRange = cm.DecoyRadarSize * activeSens;
            if (distCloud > decoyRange)
                continue;

            var netDecoy = GetNetEntity(decoyUid);
            newContacts[netDecoy] = new SensorContact
            {
                TargetGrid = netDecoy,
                WorldPosition = decoyCenter,
                Range = distCloud,
                Level = DetectionLevel.Detected,
                Flags = SensorContactFlags.ActiveRadar | SensorContactFlags.Decoy,
                LastSeen = now,
                Designation = GetTrackDesignation(decoyUid),
                LockStrength = 100, // I dont care
            };
            locallySensed.Add(netDecoy);
        }

        if (changedMap)
            return;
        foreach (var (key, old) in sensors.PreviousContacts)
        {
            if (newContacts.ContainsKey(key) || now - old.LastSeen > sensors.ContactStaleTime)
                continue;
            newContacts[key] = old with { Flags = old.Flags | SensorContactFlags.Lost };
        }
    }

    private void ApplyIllumination()
    {
        foreach (var (source, target) in _liveIllumination)
        {
            var net = GetNetEntity(source);
            var position = _gridWorldPos[source];
            foreach (var (uid, sensors) in _observers)
            {
                if (uid != target && Transform(uid).GridUid != target)
                    continue;

                if (!sensors.LocallySensed.Contains(net))
                {
                    sensors.Contacts[net] = new SensorContact
                    {
                        TargetGrid = net,
                        WorldPosition = position,
                        Range = Vector2.Distance(_gridWorldPos[uid], position),
                        Level = DetectionLevel.PartialDetected,
                        LastSeen = _timing.CurTime,
                        Designation = GetTrackDesignation(source, _designations[source]),
                    };
                    sensors.LocallySensed.Add(net);
                }

                var contact = sensors.Contacts[net];
                contact.Flags |= SensorContactFlags.PassiveRadar;
                sensors.Contacts[net] = contact;
            }
        }
    }

    private static float GetAspectRcs(Vector2 delta, float dist, float width, float height, Angle worldRot)
    {
        if (dist < 0.001f)
            return MathF.Max(width, height);

        var local = (-worldRot).RotateVec(delta / dist);

        var proj = width * MathF.Abs(local.Y) + height * MathF.Abs(local.X);
        var minRcs = MathF.Min(width, height) * ArsMinRcsFraction;
        return MathF.Max(proj, minRcs);
    }

    private float GetOcclusionRangeMul(
        Vector2 ourPos,
        Vector2 targetPos,
        float dist,
        float targetDiag,
        EntityUid selfUid,
        EntityUid targetUid,
        List<EntityUid> mapGrids)
    {
        if (dist < 1f || targetDiag <= 0.001f)
            return 1f;

        var invDistSq = 1f / (dist * dist);
        var mul = 1f;

        foreach (var occUid in mapGrids)
        {
            if (occUid == selfUid || occUid == targetUid)
                continue;
            if (!_diagonalCache.TryGetValue(occUid, out var occDiag) || occDiag < ArsOcclusionMinDiag)
                continue;
            if (!_gridWorldPos.TryGetValue(occUid, out var occPos))
                continue;

            var embed = (targetPos - occPos).Length();
            var embedRadius = occDiag * 0.55f;
            if (embed < embedRadius)
            {
                var depth = embed / embedRadius;
                var size = targetDiag / (targetDiag + occDiag);
                mul *= MathF.Max(ArsOcclusionFloor, depth * depth * size);
                if (mul <= ArsOcclusionFloor)
                    return ArsOcclusionFloor;
                continue;
            }

            var toOcc = occPos - ourPos;
            var toTgt = targetPos - ourPos;
            var t = (toOcc.X * toTgt.X + toOcc.Y * toTgt.Y) * invDistSq;
            if (t is <= 0.02f or >= 0.98f)
                continue;

            var closest = ourPos + toTgt * t;
            var lateral = (occPos - closest).Length();
            var half = occDiag * 0.5f;
            if (lateral > half)
                continue;

            var sizeRatio = targetDiag / (targetDiag + occDiag);
            var center = 1f - lateral / half;
            center *= center;
            var atten = sizeRatio * (1f - 0.9f * center);
            mul *= Math.Clamp(atten, ArsOcclusionFloor, 1f);
            if (mul <= ArsOcclusionFloor)
                return ArsOcclusionFloor;
        }

        return mul;
    }

    private void GetSensitivities(
        List<(EntityUid Uid, ShipSensorComponent Sens, TransformComponent Xform)> hardware,
        Angle bearing,
        out float passive,
        out float active,
        out float standby,
        out float ir,
        bool collectFcr = false)
    {
        passive = 0f;
        active = 0f;
        standby = 0f;
        ir = 0f;

        foreach (var (uid, sens, sensXform) in hardware)
        {
            if (!InArc(sens, sensXform, bearing))
                continue;

            switch (sens.SensorType)
            {
                case SensorType.PassiveRadar:
                    passive = MathF.Max(passive, sens.Sensitivity);
                    break;
                case SensorType.ActiveRadar:
                {
                    var s = sens.Sensitivity * GetRadarMultiplier(uid, bearing, sens.ChaffResistance);
                    if (sens.ActiveMode)
                    {
                        active = MathF.Max(active, s);
                        if (collectFcr && sens.CanProvideLock)
                            _fcrCandidates.Add((uid, s));
                    }
                    else
                        standby = MathF.Max(standby, s);
                    break;
                }
                case SensorType.Infrared:
                    ir = MathF.Max(ir, sens.Sensitivity);
                    break;
            }
        }
    }

    private bool InArc(ShipSensorComponent sens, TransformComponent sensXform, Angle targetWorldBearing)
    {
        if (sens.ArcDegrees >= 360f)
            return true;

        Angle center;
        if (sens.GridRelativeArc)
        {
            var gridUid = sensXform.GridUid;
            Angle gridRot;
            if (gridUid != null && _gridWorldRot.TryGetValue(gridUid.Value, out var cached))
                gridRot = cached;
            else if (gridUid != null)
                gridRot = _xform.GetWorldRotation(gridUid.Value);
            else
                gridRot = _xform.GetWorldRotation(sensXform);

            center = gridRot + Angle.FromDegrees(sens.ArcOffset + 90);
        }
        else
        {
            center = Angle.FromDegrees(sens.ArcOffset + 90);
        }

        var half = Angle.FromDegrees(sens.ArcDegrees * 0.5f);
        var delta = Angle.ShortestDistance(center, targetWorldBearing);
        return Math.Abs(delta.Theta) <= half.Theta;
    }

    private static DetectionLevel BestLevel(DetectionLevel a, DetectionLevel b)
    {
        return (int)a <= (int)b ? a : b;
    }
}
