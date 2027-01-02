using Content.Server._Mono.AlertLevel;
using Content.Server.GameTicking;
using Content.Server.Station.Systems;
using Content.Shared.GameTicking;
using Content.Shared.Shuttles.Systems;

namespace Content.Server._Mono.Detection;

public sealed partial class ApplyIFFFlagsOnFirstSpawnSystem : EntitySystem
{
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private SharedShuttleSystem _shuttle = default!;
    [Dependency] private StationSystem _station = default!;
    [Dependency] private WarLevelSystem _warLevel = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnPlayerSpawnComplete);
    }

    private void OnPlayerSpawnComplete(PlayerSpawnCompleteEvent ev)
    {
        var grid = _station.GetLargestGrid(ev.Station);
        if (grid == null)
            return;
        var gridUid = grid.Value;
        if (!TryComp<ApplyIFFFlagsOnFirstSpawnComponent>(gridUid, out var applyComp) || applyComp.Triggered)
            return;

        var warQuery = EntityQueryEnumerator<WarLevelComponent>();
        var skipWarCheck = applyComp.TotalWarPresets.Count > 0 && _ticker.CurrentPreset is { } currentPreset && !applyComp.TotalWarPresets.Contains(currentPreset.ID);
        while (warQuery.MoveNext(out var uid, out var warLevelComp))
        {
            if (skipWarCheck)
                break;
            if (_warLevel.GetWarLevel(uid, warLevelComp) && !applyComp.ApplyOnTotalWar)
                return;
        }

        _shuttle.AddIFFFlag(gridUid, applyComp.AddFlags, ignoreReadOnly: true);
        _shuttle.RemoveIFFFlag(gridUid, applyComp.RemoveFlags, ignoreReadOnly: true);

        applyComp.Triggered = true;
    }
}