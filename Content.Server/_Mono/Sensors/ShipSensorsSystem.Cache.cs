using System.Numerics;
using Robust.Shared.Map;
using Content.Shared._Mono.Detection;
using Content.Shared._Mono.FireControl;
using Content.Shared._Mono.Sensors;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Map.Components;
using Content.Shared._Mono.Ships.Components.Hullmods;

namespace Content.Server._Mono.Sensors;

public sealed partial class ShipSensorsSystem
{
    private Dictionary<EntityUid, string?> _designations = new();

    private void BuildSignatureCaches()
    {
        _designations.Clear();
        _emissionsCache.Clear();
        _thermalCache.Clear();
        _diagonalCache.Clear();
        _widthCache.Clear();
        _heightCache.Clear();
        _gridWorldPos.Clear();
        _gridMapId.Clear();
        _gridWorldRot.Clear();
        _gridsByMap.Clear();

        foreach (var list in _hardwareByGrid.Values)
        {
            list.Clear();
        }

        foreach (var list in _installed.Values)
            list.Clear();

        var sensQ = EntityQueryEnumerator<ShipSensorComponent, TransformComponent>();
        while (sensQ.MoveNext(out var uid, out var sens, out var xform))
        {
            if (xform.GridUid is not { } grid)
                continue;

            if (!_installed.TryGetValue(grid, out var installed))
                _installed[grid] = installed = new();
            installed.Add(uid);

            if (!_hardwareByGrid.TryGetValue(grid, out var list))
            {
                list = new List<(EntityUid, ShipSensorComponent, TransformComponent)>(8);
                _hardwareByGrid[grid] = list;
            }

            if (!sens.Enabled || !IsSensorPowered(uid))
                continue;

            list.Add((uid, sens, xform));

            if (sens is not { ActiveMode: true, SensorType: SensorType.ActiveRadar })
                continue;
            var watts = SensitivityToRadarWatts(sens.Sensitivity);
            if(TryComp<ShipRadarEmissionReductionGridComponent>(grid, out var emcon))
                watts *= emcon.ReductionCoefficient;
            if (!_emissionsCache.TryGetValue(grid, out var cur) || watts > cur){
                _emissionsCache[grid] = watts;
            }
        }

        var globalMaxDiagonal = 0f;
        var globalMaxEmissions = 0f;
        var globalMaxThermal = 0f;

        var gridQ = EntityQueryEnumerator<MapGridComponent, TransformComponent>();
        while (gridQ.MoveNext(out var gridUid, out var grid, out var xform))
        {
            var aabb = grid.LocalAABB;
            var w = aabb.Width;
            var h = aabb.Height;
            var diagonal = MathF.Sqrt(w * w + h * h);
            if(TryComp<ShipRadarCrossSectionReducedGridComponent>(gridUid, out var coating)){
                w *= coating.ReductionCoefficient;
                h *= coating.ReductionCoefficient;
            }
            _widthCache[gridUid] = w;
            _heightCache[gridUid] = h;
            _diagonalCache[gridUid] = diagonal;
            if (diagonal > globalMaxDiagonal)
                globalMaxDiagonal = diagonal;

            _gridWorldPos[gridUid] = _xform.GetWorldPosition(xform);
            _gridMapId[gridUid] = xform.MapID;
            _gridWorldRot[gridUid] = _xform.GetWorldRotation(xform);

            if (!_gridsByMap.TryGetValue(xform.MapID, out var mapList))
            {
                mapList = new List<EntityUid>(32);
                _gridsByMap[xform.MapID] = mapList;
            }
            mapList.Add(gridUid);
            if (!TryComp<IFFComponent>(gridUid, out var iff))
                _designations[gridUid] = MetaData(gridUid).EntityName;
            else if ((iff.Flags & IFFFlags.Hide) == 0)
                _designations[gridUid] = (iff.Flags & (IFFFlags.HideLabel | IFFFlags.HideLabelAlways)) == 0 ? iff.Address : null;

            var thermal = 0f;
            if (TryComp<ThermalSignatureComponent>(gridUid, out var heat))
                thermal = MathF.Max(heat.TotalHeat, 0f);
            if(TryComp<ShipThermalSignatureReductionGridComponent>(gridUid, out var insulation))
                thermal *= insulation.ReductionCoefficient;
            _thermalCache[gridUid] = thermal;
            if (thermal > globalMaxThermal)
                globalMaxThermal = thermal;

            if (_emissionsCache.TryGetValue(gridUid, out var emissions))
                globalMaxEmissions = MathF.Max(globalMaxEmissions, emissions);
        }

        _globalMaxDiagonal = globalMaxDiagonal;
        _globalMaxEmissions = globalMaxEmissions;
        _globalMaxThermal = globalMaxThermal;
    }

    private void BuildIlluminationCache()
    {
        _illuminationPairs.Clear();
        _liveIllumination.Clear();
        _illuminatingRadars.Clear();

        var q = EntityQueryEnumerator<FireControlConsoleComponent, TransformComponent>();
        while (q.MoveNext(out _, out var console, out var xform))
        {
            if (console.LockedTarget is not { } locked || !Exists(locked))
                continue;

            if (xform.GridUid is not { } illuminatorGrid || !_designations.ContainsKey(illuminatorGrid))
                continue;

            var lockedGrid = Transform(locked).GridUid ?? locked;
            _illuminationPairs.Add((illuminatorGrid, lockedGrid));
        }
    }

    private List<(RadarCountermeasureComponent Comp, Vector2 Position, MapId Map)> _activeChaff = new();
    private List<RadarCountermeasureSystem.ChaffArc> _chaffArcs = new();
    private Dictionary<EntityUid, (int Start, int End)> _radarArcs = new();

    private void BuildDecoyCache()
    {
        _activeChaff.Clear();
        _activeDecoys.Clear();

        var q = EntityQueryEnumerator<RadarCountermeasureComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var cm, out var xform))
        {
            if (!cm.Active)
                continue;

            var position = _xform.GetWorldPosition(xform);
            _activeChaff.Add((cm, position, xform.MapID));
            if (cm.DecoyContacts > 0)
                _activeDecoys.Add((uid, cm, position, xform.MapID));
        }
    }

    private void CacheRadarArcs(EntityUid uid, TransformComponent radar)
    {
        if (_activeChaff.Count == 0)
            return;

        var position = _xform.GetWorldPosition(radar);
        var start = _chaffArcs.Count;
        foreach (var (cm, center, map) in _activeChaff)
        {
            if (map == radar.MapID && RadarCountermeasureSystem.GetArc(center - position, cm) is { } arc)
                _chaffArcs.Add(arc);
        }

        if (_chaffArcs.Count != start)
            _radarArcs[uid] = (start, _chaffArcs.Count);
    }

    private float GetRadarMultiplier(EntityUid uid, Angle bearing, float resistance)
    {
        if (_chaffArcs.Count == 0 || !_radarArcs.TryGetValue(uid, out var range))
            return 1f;

        var worst = 0f;
        for (var i = range.Start; i < range.End; i++)
        {
            var attenuation = _chaffArcs[i].Attenuation(bearing);
            if (attenuation > worst)
                worst = attenuation;
        }

        return RadarCountermeasureSystem.ApplyResistance(worst, resistance);
    }
}
