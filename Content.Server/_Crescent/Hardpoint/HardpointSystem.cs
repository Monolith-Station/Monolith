using Content.Server._Mono.FireControl;
using Content.Server._Mono.SpaceArtillery;
using Content.Server._Mono.SpaceArtillery.Components;
using Content.Server.DeviceLinking.Systems;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared.DeviceLinking.Events;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;

namespace Content.Server._Crescent.Hardpoint;

/// <summary>
/// This handles...
/// </summary>
public class HardpointSystem : SharedHardpointSystem
{
    [Dependency] private FireControlSystem _fcsSystem = default!;
    [Dependency] private DeviceLinkSystem _signalSystem = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    // Explosions can cause a lot of lookups and events to fire. So we time-limit it based on grids
    // Mono Start
    private const float UpdateDelay = 0.25f;
    private float _refreshDelay;
    private HashSet<EntityUid> _queuedGrids = new();
    private HashSet<EntityUid> _refreshingGrids = new();
    // Mono End
    /// <inheritdoc/>
    public override void Initialize()
    {
        SubscribeLocalEvent<FireControllableComponent, AnchorStateChangedEvent>(OnControllableAnchor); // Mono
        SubscribeLocalEvent<HardpointComponent, HardpointCannonAnchoredEvent>(OnCannonAnchor);
        SubscribeLocalEvent<HardpointComponent, HardpointCannonDeanchoredEvent>(OnCannonDeanchor);
        SubscribeLocalEvent<HardpointFixedMountComponent, SignalReceivedEvent>(OnSignalReceived);
    }
    private void OnSignalReceived(EntityUid uid, HardpointFixedMountComponent component, ref SignalReceivedEvent args)
    {
        if (!TryComp<HardpointComponent>(uid, out var hard))
            return;
        if (hard.anchoring is null)
            return;
        if (!TryComp<GunComponent>(hard.anchoring.Value, out var gun))
            return;

        var gridUid = Transform(uid).GridUid;
        if (gridUid != null && HasComp<SpaceArtilleryDisabledGridComponent>(gridUid))
        {
                return;
        }

        if (args.Port == component.Trigger)
            _gun.AttemptShoot(hard.anchoring.Value, gun);
        var autoShoot = EnsureComp<AutoShootGunComponent>(hard.anchoring.Value);
        if (args.Port == component.Toggle)
            _gun.SetEnabled(hard.anchoring.Value, autoShoot, !autoShoot.Enabled);
    }

    // Mono Start
    private void OnControllableAnchor(EntityUid uid, FireControllableComponent comp, ref AnchorStateChangedEvent args)
    {
        if (args.Transform.GridUid is { } grid)
            QueueHardpointRefresh(grid);
    }

    private void QueueHardpointRefresh(EntityUid grid)
    {
        if (TerminatingOrDeleted(grid) || !HasComp<FireControlGridComponent>(grid))
            return;

        if (_queuedGrids.Count == 0)
            _refreshDelay = UpdateDelay;
        _queuedGrids.Add(grid);
    }
    // Mono End


    public void OnCannonAnchor(EntityUid uid, HardpointComponent comp, ref HardpointCannonAnchoredEvent args)
    {
        // This is just for turret-cannons!
        if (!HasComp<FireControllableComponent>(args.cannonUid)) // Mono
            return;
        QueueHardpointRefresh(args.gridUid);
    }

    public void OnCannonDeanchor(EntityUid uid, HardpointComponent comp, ref HardpointCannonDeanchoredEvent args)
    {
        // This is just for turret-cannons!
        if (!HasComp<FireControllableComponent>(args.CannonUid)) // Mono
            return;
        QueueHardpointRefresh(args.gridUid);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // Mono Start
        if (_queuedGrids.Count == 0 || (_refreshDelay -= frameTime) > 0f)
            return;

        (_queuedGrids, _refreshingGrids) = (_refreshingGrids, _queuedGrids);
        foreach (var grid in _refreshingGrids)
        {
            if (!TerminatingOrDeleted(grid) && TryComp<FireControlGridComponent>(grid, out var fireControl))
                _fcsSystem.RefreshControllables(grid, fireControl);
        }
        _refreshingGrids.Clear();
        // Mono End
    }
}
