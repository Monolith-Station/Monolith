// SPDX-FileCopyrightText: 2024 Dvir
// SPDX-FileCopyrightText: 2024 Ed
// SPDX-FileCopyrightText: 2024 SlamBamActionman
// SPDX-FileCopyrightText: 2024 Whatstone
// SPDX-FileCopyrightText: 2025 Ilya246
//
// SPDX-License-Identifier: MPL-2.0

using Content.Shared.Damage;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map;
using Content.Server.NPC.Components; // Mono
using Content.Server.Power.Components; // Frontier
using Content.Server.Power.EntitySystems; // Frontier
using Content.Shared.Interaction; // Frontier
using Content.Shared.Examine; // Frontier
using Content.Server.Popups; // Frontier
using Content.Shared.Power; // Frontier

namespace Content.Server.Weapons.Ranged.Systems;

public sealed partial class GunSystem
{
    [Dependency] public PopupSystem _popup = default!; // Frontier
    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        /*
         * On server because client doesn't want to predict other's guns.
         */

        // Automatic firing without stopping if the AutoShootGunComponent component is exist and enabled
        var query = EntityQueryEnumerator<GunComponent>();

        while (query.MoveNext(out var uid, out var gun))
        {
            if (gun.BurstActivated)
            {
                var parent = _transform.GetParentUid(uid);
                // Mono Start
                if (TryComp<NPCRangedCombatComponent>(parent, out var holder) && holder.DeckGun == uid ||
                    TryComp<NPCRangedCombatComponent>(uid, out var turret) && turret.DeckGun == uid)
                    continue;
                // Mono End
                if (_damageableQuery.HasComp(parent))
                    AttemptShoot(parent, uid, gun, gun.ShootCoordinates ?? new EntityCoordinates(uid, gun.DefaultDirection), gun.PhaseProjectiles); // Mono
                else
                    AttemptShoot(uid, uid, gun);

                // Mono Start
                if (!gun.BurstActivated && _autoShootGunQuery.TryComp(uid, out var timed))
                {
                    if (timed.RemainingTime <= TimeSpan.Zero)
                        gun.PhaseProjectiles = false;

                    if (timed.ClearAimAfterBurst)
                    {
                        timed.ClearAimAfterBurst = false;
                        if (!timed.Enabled && timed.RemainingTime <= TimeSpan.Zero)
                            gun.ShootCoordinates = null;
                    }
                }
                // Mono End
            }
            else if (_autoShootGunQuery.TryComp(uid, out var autoShoot))
            {
                // Mono Start
                if (autoShoot.RemainingTime <= TimeSpan.Zero)
                {
                    if (!autoShoot.Enabled)
                        continue;
                }
                else
                {
                    if (!autoShoot.Enabled && gun.SelectedMode == SelectiveFire.FullAuto &&
                        gun.ShotCounter == 0 && gun.NextFire < Timing.CurTime)
                        gun.NextFire = Timing.CurTime;

                    autoShoot.RemainingTime -= TimeSpan.FromSeconds(frameTime);
                }

                AttemptShoot(uid, uid, gun);

                if (autoShoot.RemainingTime <= TimeSpan.Zero && !gun.BurstActivated)
                    gun.PhaseProjectiles = false;

                if (autoShoot.RemainingTime <= TimeSpan.Zero && !autoShoot.Enabled)
                {
                    autoShoot.RemainingTime = TimeSpan.Zero;
                    if (gun.BurstActivated)
                    {
                        autoShoot.ClearAimAfterBurst = true;
                        continue;
                    }

                    gun.ShootCoordinates = null;
                    if (gun.ShotCounter != 0)
                    {
                        gun.ShotCounter = 0;
                        Dirty(uid, gun);
                    }
                }
                // Mono End
            }
        }
    }

    // Mono
    public bool CanRefreshTimedFire(EntityUid uid, GunComponent gun)
    {
        return gun.SelectedMode == SelectiveFire.FullAuto && gun.ShotCounter > 0 &&
               _autoShootGunQuery.TryComp(uid, out var auto) && !auto.Enabled && auto.RemainingTime > TimeSpan.Zero;
    }

    // New Frontiers - Shuttle Gun Power Draw - makes shuttle guns require power if they
    // have an ApcPowerReceiverComponent
    // This code is licensed under AGPLv3. See AGPLv3.txt
    private void OnGunExamine(EntityUid uid, AutoShootGunComponent component, ExaminedEvent args)
    {
        // Powered is already handled by other power components
        var enabled = Loc.GetString(component.On ? "gun-comp-enabled" : "gun-comp-disabled");

        args.PushMarkup(enabled);
    }

    private void OnActivateGun(EntityUid uid, AutoShootGunComponent component, ActivateInWorldEvent args)
    {
        if (args.Handled || !args.Complex)
            return;

        component.On ^= true;

        if (!component.On)
        {
            if (TryComp<ApcPowerReceiverComponent>(uid, out var apcPower) && component.OriginalLoad != 0)
                apcPower.Load = 1;

            DisableGun(uid, component);
            args.Handled = true;
            _popup.PopupEntity(Loc.GetString("auto-fire-disabled"), uid, args.User);
        }
        else if (CanEnable(uid, component))
        {
            if (TryComp<ApcPowerReceiverComponent>(uid, out var apcPower) && component.OriginalLoad != apcPower.Load)
                apcPower.Load = component.OriginalLoad;

            EnableGun(uid, component);
            args.Handled = true;
            _popup.PopupEntity(Loc.GetString("auto-fire-enabled"), uid, args.User);
        }
        else
        {
            _popup.PopupEntity(Loc.GetString("auto-fire-enabled-no-power"), uid, args.User);
        }
    }

    /// <summary>
    /// Tries to disable the AutoShootGun.
    /// </summary>
    public void DisableGun(EntityUid uid, AutoShootGunComponent component)
    {
        if (component.CanFire)
            component.CanFire = false;
    }

    public bool CanEnable(EntityUid uid, AutoShootGunComponent component)
    {
        var xform = Transform(uid);

        // Must be anchored to fire.
        if (!xform.Anchored)
            return false;

        // No power needed? Always works.
        if (!HasComp<ApcPowerReceiverComponent>(uid))
            return true;

        // Not switched on? Won't work.
        if (!component.On)
            return false;

        return this.IsPowered(uid, EntityManager);
    }

    public void EnableGun(EntityUid uid, AutoShootGunComponent component, TransformComponent? xform = null)
    {
        if (!component.CanFire)
            component.CanFire = true;
    }

    private void OnAnchorChange(EntityUid uid, AutoShootGunComponent component, ref AnchorStateChangedEvent args)
    {
        if (args.Anchored && CanEnable(uid, component))
            EnableGun(uid, component);
        else
            DisableGun(uid, component);
    }

    private void OnGunInit(EntityUid uid, AutoShootGunComponent component, ComponentInit args)
    {
        if (TryComp<ApcPowerReceiverComponent>(uid, out var apcPower) && component.OriginalLoad == 0)
            component.OriginalLoad = apcPower.Load;

        if (!component.On)
            return;

        if (CanEnable(uid, component))
            EnableGun(uid, component);
    }

    private void OnGunShutdown(EntityUid uid, AutoShootGunComponent component, ComponentShutdown args)
    {
        DisableGun(uid, component);
    }

    private void OnPowerChange(EntityUid uid, AutoShootGunComponent component, ref PowerChangedEvent args)
    {
        if (args.Powered && CanEnable(uid, component))
            EnableGun(uid, component);
        else
            DisableGun(uid, component);
    }
    // End of modified code
}
