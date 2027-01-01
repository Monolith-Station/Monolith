using System.Reflection.Metadata.Ecma335;
using Content.Shared._Mono.ShipGuns;
using Content.Shared.Construction;
using Content.Shared.Construction.Components;
using Content.Shared.Construction.EntitySystems;
using Content.Shared.Destructible;
using Content.Shared.Examine;
using Content.Shared.Popups;
using Content.Shared.Weapons.Ranged.Systems; // Mono
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Network; // Mono

namespace Content.Shared._Crescent.Hardpoints;

/// <summary>
/// This handles...
/// </summary>
public class SharedHardpointSystem : EntitySystem
{
    [Dependency] private SharedTransformSystem _transformSystem = default!;
    [Dependency] private SharedMapSystem _mapSystem = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private INetManager _net = default!; // Mono

    //used for logging, don't touch this
    private ISawmill _sawmill = default!;
    /// <inheritdoc/>
    public override void Initialize()
    {
        // Mono Start
        if (_net.IsServer)
        {
            SubscribeLocalEvent<HardpointAnchorableOnlyComponent, AnchorStateChangedEvent>(OnAnchorChange);
            SubscribeLocalEvent<HardpointAnchorableOnlyComponent, MapInitEvent>(OnMapLoad);
            SubscribeLocalEvent<HardpointComponent, AnchorStateChangedEvent>(OnHardpointAnchor);
            SubscribeLocalEvent<HardpointComponent, MapInitEvent>(OnHardpointMapInit);
            SubscribeLocalEvent<HardpointAnchorableOnlyComponent, ComponentShutdown>(OnShipgunRemove);
            SubscribeLocalEvent<HardpointComponent, ComponentShutdown>(OnHardpointRemove);
        }
        // Mono End
        SubscribeLocalEvent<HardpointAnchorableOnlyComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<HardpointAnchorableOnlyComponent, AttemptShootEvent>(OnAttemptShoot); // Mono
        _sawmill = IoCManager.Resolve<ILogManager>().GetSawmill("crescent.hardpoints");
    }

    public void OnMapLoad(EntityUid uid, HardpointAnchorableOnlyComponent comp, ref MapInitEvent args)
    {
        if (!Transform(uid).Anchored) // Mono
            return;
        if (TryAnchorToHardpoint(uid, comp))
            return;
        _sawmill.Debug(
            $"Hardpoint-only weapon had no hardpoint under itself at mapInit. {uid} , {MetaData(uid).EntityName}");
    }
    public void OnAnchorChange(EntityUid uid, HardpointAnchorableOnlyComponent component, ref AnchorStateChangedEvent args)
    {
        //this is here to prevent this code from running at the start of the round OR when you spawn a new ship.
        //otherwise, targeting computers do not see turrets. only sometimes.
        if (args.Anchored && MetaData(uid).EntityLifeStage != EntityLifeStage.MapInitialized) // Mono
            return;
        //_sawmill.Debug("ON ANCHOR CHANGE RAN" + args.Anchored.ToString());
        //LOGIC:
        /*
        "im a shipgun"
        "i just got anchored or deanchored!"
        "if i got anchored, let me check if I've got a valid hardpoint under me."
            "if yes, then set the values properly and stay anchored."
            "if no, then and send a popup. the values were never set, so the gun can't fire anyway."
        "if i just got deanchored,"
            "de-set all the values, then de-anchor the gun too."
        */
        if (args.Anchored)
        {
            if (TryAnchorToHardpoint(uid, component)) //if it's a valid hardpoint, then we're good. this function also sets the values properly.
            {
                return;
            }
            else
            {
                //_transformSystem.Unanchor(uid); //if it's not / we dont have a hardpoint under it, kick that shit out
                //play sound effect
                _popup.PopupEntity(Loc.GetString("gunnery-hardpoint-not-mounted"), uid); // Mono
                return;
            }
        }

        UnlinkGun(uid, component); // Mono
    }

    // Mono Start
    private void OnHardpointAnchor(EntityUid target, HardpointComponent comp, ref AnchorStateChangedEvent args)
    {
        if (!args.Anchored)
            ReleaseGun(target, comp, unanchor: !args.Reanchoring && !TerminatingOrDeleted(target));
        else if (MetaData(target).EntityLifeStage == EntityLifeStage.MapInitialized)
            TryLinkGunOnTile(target, comp);
    }

    private void OnHardpointMapInit(EntityUid uid, HardpointComponent component, ref MapInitEvent args)
    {
        TryLinkGunOnTile(uid, component);
    }

    private void OnAttemptShoot(Entity<HardpointAnchorableOnlyComponent> ent, ref AttemptShootEvent args)
    {
        if (ent.Comp.anchoredTo == null || !Transform(ent).Anchored)
            args.Cancelled = true;
    }

    // Mono Start
    public static bool CanLinkGun(HardpointComponent hardpoint, HardpointAnchorableOnlyComponent weapon)
    {
        return weapon.anchoredTo == null && TypesCompatible(hardpoint.CompatibleTypes, weapon.CompatibleTypes) &&
               SizeCompatible(hardpoint.CompatibleSizes, weapon.CompatibleSizes);
    }
    // Mono End

    private void TryLinkGunOnTile(EntityUid uid, HardpointComponent hardpoint)
    {
        if (!TryGetAnchoredTile(uid, out var grid, out var tile) || IsOccupied(uid, hardpoint))
            return;

        foreach (var gun in _mapSystem.GetAnchoredEntities(grid, tile))
        {
            if (!IsLive(gun) || !TryComp<HardpointAnchorableOnlyComponent>(gun, out var weapon) ||
                !CanLinkGun(hardpoint, weapon)) // Mono
                continue;

            AnchorEntityToHardpoint(gun, uid, weapon, hardpoint, grid);
            return;
        }
    }

    private void OnHardpointRemove(EntityUid uid, HardpointComponent component, ComponentShutdown args)
    {
        ReleaseGun(uid, component, unanchor: !TerminatingOrDeleted(uid));
    }

    private void ReleaseGun(EntityUid mount, HardpointComponent hardpoint, bool unanchor)
    {
        if (hardpoint.anchoring is not { } gun)
            return;

        if (!TryComp<HardpointAnchorableOnlyComponent>(gun, out var weapon) || weapon.anchoredTo != mount)
        {
            hardpoint.anchoring = null;
            if (!TerminatingOrDeleted(mount))
                Dirty(mount, hardpoint);
            return;
        }

        UnlinkGun(gun, weapon);
        if (unanchor && weapon.anchoredTo == null && IsLive(gun) &&
            TryComp(gun, out TransformComponent? xform) && xform.Anchored)
            _transformSystem.Unanchor(gun, xform);
    }

    private void UnlinkGun(EntityUid gun, HardpointAnchorableOnlyComponent weapon)
    {
        if (weapon.anchoredTo is not { } mount)
            return;

        weapon.anchoredTo = null;
        if (!TerminatingOrDeleted(gun))
            Dirty(gun, weapon);

        if (!TryComp<HardpointComponent>(mount, out var hardpoint) || hardpoint.anchoring != gun)
            return;

        hardpoint.anchoring = null;
        if (!TerminatingOrDeleted(mount))
            Dirty(mount, hardpoint);

        var grid = Transform(mount).GridUid ?? Transform(gun).GridUid;
        if (grid is { } gridUid && IsLive(gridUid))
            RaiseLocalEvent(mount, new HardpointCannonDeanchoredEvent { CannonUid = gun, gridUid = gridUid });
    }

    private bool IsLive(EntityUid uid) => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);

    private bool IsOccupied(EntityUid mount, HardpointComponent hardpoint)
    {
        return hardpoint.anchoring is { } gun && IsLive(gun) &&
            TryComp<HardpointAnchorableOnlyComponent>(gun, out var weapon) && weapon.anchoredTo == mount;
    }

    private bool TryGetAnchoredTile(EntityUid uid, out Entity<MapGridComponent> grid, out Vector2i tile)
    {
        grid = default;
        tile = default;
        var xform = Transform(uid);
        if (!IsLive(uid) || !xform.Anchored || xform.GridUid is not { } gridUid || !IsLive(gridUid) ||
            !TryComp<MapGridComponent>(gridUid, out var map) || !_transformSystem.TryGetGridTilePosition((uid, xform), out tile, map))
            return false;

        grid = (gridUid, map);
        return true;
    }
    // Mono End

    /// <summary>
    /// Mono - this is used for when shipguns are destroyed, but this ALSO runs when the grid is deleted.
    /// </summary>
    /// <param name="uid"></param>
    /// <param name="component"></param>
    /// <param name="args"></param>
    private void OnShipgunRemove(EntityUid uid, HardpointAnchorableOnlyComponent component, ComponentShutdown args)
    {
        UnlinkGun(uid, component);
    }


    /// <summary>
    /// Returns true/false based on if we are able to anchor something here or not.
    /// TRUE: we're good to anchor here, hardpoint fits/exists.
    /// FALSE: there is no hardpoint/it's of the wrong type
    /// </summary>
    /// <param name="uid"></param>
    /// <param name="component"></param>
    /// <returns></returns>
    public bool TryAnchorToHardpoint(EntityUid uid, HardpointAnchorableOnlyComponent component)
    {
        //_sawmill.Debug("TRY ANCHOR TO HARDPOINT RAN");
        // Mono Start
        if (!TryGetAnchoredTile(uid, out var grid, out var tile))
            return false;

        foreach (var entity in _mapSystem.GetAnchoredEntities(grid, tile))
        {
            // Mono End
            if (!TryComp<HardpointComponent>(entity, out var hardComp))
                continue;
            if (!TypesCompatible(hardComp.CompatibleTypes, component.CompatibleTypes))
                continue;
            if (!SizeCompatible(hardComp.CompatibleSizes, component.CompatibleSizes))
                continue;
            // Mono Start
            if (!IsLive(entity))
                continue;
            if (component.anchoredTo == entity && hardComp.anchoring == uid)
                return true;
            if (IsOccupied(entity, hardComp))
                continue;
            UnlinkGun(uid, component);
            AnchorEntityToHardpoint(uid, entity, component, hardComp, grid);
            // Mono End
            return true;
        }

        return false;
    }

    private void OnExamined(Entity<HardpointAnchorableOnlyComponent> ent, ref ExaminedEvent args)
    {
        var sizeColor = Color.Yellow;
        var typeColor = Color.CornflowerBlue;

        // WELCOME TO HARDCODE CENTRAL...
        // I don't care enough to make this definable anywhere else. This would be really easy to make prototypable, but we don't need more than 5 sizes.
        // Sorry ilya.
        switch (ent.Comp.CompatibleSizes)
        {
            case weaponSizes.Superlight:
                sizeColor = Color.LightSkyBlue;
                break;
            case weaponSizes.Light:
                sizeColor = Color.MediumSpringGreen;
                break;
            case weaponSizes.Medium:
                sizeColor = Color.Gold;
                break;
            case weaponSizes.Heavy:
                sizeColor = Color.DarkOrange;
                break;
            case weaponSizes.Superheavy:
                sizeColor = Color.Crimson;
                break;
        }
        switch (ent.Comp.CompatibleTypes)
        {
            case weaponTypes.Ballistic:
                typeColor = Color.Goldenrod;
                break;
            case weaponTypes.Energy:
                typeColor = Color.DeepPink;
                break;
            case weaponTypes.Missile:
                typeColor = Color.Lime;
                break;
            case weaponTypes.Hybrid:
                typeColor = Color.Orange;
                break;
            case weaponTypes.Composite:
                typeColor = Color.YellowGreen;
                break;
            case weaponTypes.Synergy:
                typeColor = Color.Cyan;
                break;
            case weaponTypes.Universal:
                typeColor = Color.White;
                break;
        }

        args.PushMarkup(Loc.GetString("gunnery-hardpoint-examine-detail", ("size", ent.Comp.CompatibleSizes), ("sizeColor", sizeColor),  ("type", ent.Comp.CompatibleTypes), ("typeColor", typeColor)));
    }

    public void AnchorEntityToHardpoint(EntityUid target, EntityUid anchor, HardpointAnchorableOnlyComponent targetComp, HardpointComponent hardpoint, EntityUid grid)
    {
        //_sawmill.Debug("ANCHOR ENTITY TO HARDPOINT RAN");
        hardpoint.anchoring = target;
        targetComp.anchoredTo = anchor;
        _transformSystem.SetLocalRotation(target, Transform(anchor).LocalRotation);
        HardpointCannonAnchoredEvent arg = new();
        arg.cannonUid = target;
        arg.gridUid = grid;
        RaiseLocalEvent(anchor, arg);
        // Mono Start
        Dirty(target, targetComp);
        Dirty(anchor, hardpoint);
        // Mono End
    }

    public static bool TypesCompatible(weaponTypes mount, weaponTypes weapon)
    {
        return (mount & weapon) != 0;
    }

    public static bool SizeCompatible(weaponSizes mount, weaponSizes weapon)
    {
        return mount >= weapon;
    }
}
