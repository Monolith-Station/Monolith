using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.Projectiles;
using Content.Shared._Mono.Sensors;
using Content.Shared._Mono.ShipGuns;
using Content.Shared._Mono.Ships;
using Content.Shared.Damage;
using Content.Shared.Explosion.Components;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Prototypes;
using Robust.Shared.Spawners;

namespace Content.Client._Mono.Shipyard.UI;

public sealed partial class VesselReferenceWindow
{
    [Dependency] private IComponentFactory _factory = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private void ShowCard(int index)
    {
        if (LayoutView.Selected >= 0)
            _equipment[LayoutView.Selected].Button.Pressed = false;
        LayoutView.Selected = index;
        var (item, button) = _equipment[index];
        button.Pressed = true;
        if (_category == null)
            DisplaySpecs(item.Prototype);
    }

    private void DisplaySpecs(EntityPrototype? proto)
    {
        CardScroll.VScroll = 0;
        CardBox.RemoveAllChildren();
        if (proto == null)
            return;

        CardBox.AddChild(new RichTextLabel { Text = proto.Name, StyleClasses = { "LabelHeading" } });
        CardBox.AddChild(new Label { Text = _loc.GetString("vessel-reference-specs"), StyleClasses = { "LabelKeyText" } });
        if (_catalog.Ammunition.TryGetValue(proto, out var ammo))
            AddAmmoSpecs(ammo);
        else
            AddSpecs(proto);
        CardBox.AddChild(new RichTextLabel { Text = proto.Description, Margin = new Thickness(0, 6) });
    }

    private void DisplayHullmodDesc(string hullmodKey)
    {
        if (LayoutView.Selected >= 0)
            _equipment[LayoutView.Selected].Button.Pressed = false;
        LayoutView.Selected = -1; // deselect everything

        CardScroll.VScroll = 0;
        CardBox.RemoveAllChildren();

        CardBox.AddChild(new RichTextLabel { Text = _loc.GetString($"vessel-reference-hullmod-{hullmodKey}"), StyleClasses = { "LabelHeading" }});
        CardBox.AddChild(new Label { Text = _loc.GetString("vessel-reference-hullmod-description-label"), StyleClasses = { "LabelKeyText" }});
        CardBox.AddChild(new RichTextLabel { Text = _loc.GetString($"vessel-reference-hullmod-description-{hullmodKey}")});
    }

    private string Measure(string unit, double value) =>
        _loc.GetString($"vessel-reference-unit-{unit}", ("value", value.ToString("0.##")));

    private void AddSpecs(EntityPrototype proto)
    {
        void Stat(string key, string value) => Row(CardBox, key, value);
        string Kind(Enum value) => _loc.GetString($"vessel-reference-kind-{value}");
        string YesNo(bool value) => _loc.GetString(value ? "vessel-reference-yes" : "vessel-reference-no");

        if (proto.TryComp<ShipGunClassComponent>(out var gunClass, _factory))
            Stat("class", Kind(gunClass.Class));
        if (proto.TryComp<HardpointAnchorableOnlyComponent>(out var mount, _factory))
            Stat("mount", Kind(mount.CompatibleSizes));
        if (proto.TryComp<ShipGunTypeComponent>(out var weapon, _factory))
            Stat("type", Kind(weapon.Type));
        if (proto.TryComp<GunComponent>(out var gun, _factory))
        {
            Stat("fire-rate", Measure("rpm", gun.FireRate * 60));
            if ((gun.AvailableModes & SelectiveFire.Burst) != 0)
                Stat("burst", gun.ShotsPerBurst.ToString());
            Stat("spread", Measure("degrees", gun.MaxAngle.Degrees));
            if (!proto.HasComp<HitscanBatteryAmmoProviderComponent>(_factory))
                Stat("velocity", Measure("speed", gun.ProjectileSpeed));
            if (_catalog.Feeds.TryGetValue(proto, out var feed))
                AddFeed(feed);
        }
        if (proto.TryComp<HardpointComponent>(out var hardpoint, _factory))
        {
            Stat("mount", Kind(hardpoint.CompatibleSizes));
            Stat("accepts", Kind(hardpoint.CompatibleTypes));
        }
        if (proto.TryComp<ShipSensorComponent>(out var sensor, _factory))
        {
            Stat("type", Kind(sensor.SensorType));
            Stat("sensitivity", Measure("multiplier", sensor.Sensitivity));
            Stat("arc", Measure("degrees", sensor.ArcDegrees));
            Stat("idle", Measure("watts", sensor.PowerDraw));
            if (sensor.SensorType == SensorType.ActiveRadar)
            {
                Stat("active", Measure("watts", sensor.PowerDrawActive));
                Stat("lock", YesNo(sensor.CanProvideLock));
                Stat("guidance", YesNo(sensor.CanProvideGuidance));
                Stat("tracking", YesNo(sensor.CanAutoTrack));
            }
        }
        if (proto.TryComp<ShipShieldEmitterComponent>(out var shield, _factory))
        {
            Stat("capacity", shield.DamageLimit.ToString("0.##"));
            Stat("recovery", Measure("rate", shield.HealPerSecond));
            Stat("overload", Measure("seconds", shield.DamageOverloadTimePunishment));
            Stat("base-draw", Measure("watts", shield.BaseDraw));
            Stat("max-draw", Measure("watts", shield.MaxDraw));
        }
        if (proto.TryComp<FTLDriveComponent>(out var drive, _factory))
        {
            Stat("range", Measure("meters", drive.Range));
            Stat("startup", Measure("seconds", drive.StartupTime));
            Stat("transit", Measure("seconds", drive.HyperSpaceTime));
            Stat("cooldown", Measure("seconds", drive.Cooldown));
            Stat("mass", YesNo(drive.MassAffectedDrive));
        }
    }

    private void AddFeed(VesselReferenceCatalog.WeaponFeed feed)
    {
        if (feed.Magazine != null)
            Row(CardBox, "magazine", feed.Magazine.Name);
        if (feed.Capacity is { } capacity)
            Row(CardBox, "rounds", capacity.ToString());
        if (feed.Default is not { } ammo)
            return;

        if (ammo.Projectile.TryComp<HitscanBasicRaycastComponent>(out var ray, _factory))
            Row(CardBox, "max-range", Measure("meters", ray.MaxDistance));
        CardBox.AddChild(new Label { Text = _loc.GetString("vessel-reference-ammo"), StyleClasses = { "LabelSubText" } });
        var button = EquipmentButton(ammo.Round.Name);
        button.ToggleMode = false;
        button.OnPressed += _ => ShowAmmo(ammo.Round);
        CardBox.AddChild(button);
    }

    private void AddAmmoSpecs(VesselReferenceCatalog.AmmunitionEntry ammo)
    {
        var shot = ammo.Projectile;
        if (shot.TryComp<HitscanBasicRaycastComponent>(out var ray, _factory))
            Row(CardBox, "max-range", Measure("meters", ray.MaxDistance));
        AddFlightSpecs(shot);
        if (shot.TryComp<ProjectileSpreadComponent>(out var spread, _factory))
        {
            Row(CardBox, "projectiles", $"{spread.Count}");
            Row(CardBox, "dispersion", Measure("degrees", spread.Spread.Degrees));
        }
        var impact = shot;
        if (shot.TryComp<HitscanSpawnEntityComponent>(out var spawn, _factory) &&
            _prototypes.TryIndex(spawn.SpawnedEntity, out var effect))
            impact = effect;
        if (impact.TryComp<ExplosiveComponent>(out var explosive, _factory))
            Row(CardBox, "explosion", explosive.TotalIntensity.ToString("0.##"));

        DamageSpecifier? damage = null;
        if (shot.TryComp<HitscanBasicDamageComponent>(out var beam, _factory))
            damage = beam.Damage;
        else if (shot.TryComp<ProjectileComponent>(out var projectile, _factory))
            damage = projectile.Damage;
        if (damage is { Empty: false })
        {
            CardBox.AddChild(new Label { Text = _loc.GetString("vessel-reference-damage"), StyleClasses = { "LabelKeyText" } });
            foreach (var (type, value) in damage.DamageDict)
                StatRow(CardBox, _prototypes.Index(type).LocalizedName, value.ToString());
        }
        Row(CardBox, "weapons", string.Join(", ", ammo.Weapons));
    }

    private void AddFlightSpecs(EntityPrototype shot)
    {
        float? lifetime = shot.TryComp<TimedDespawnComponent>(out var timer, _factory) ? timer.Lifetime : null;
        if (shot.TryComp<TargetGuidedComponent>(out var guided, _factory))
        {
            Row(CardBox, "guidance", _loc.GetString(guided.AllowRadarTrack
                ? "vessel-reference-guidance-command-radar"
                : "vessel-reference-guidance-command"));
            Row(CardBox, "link-timeout", Measure("seconds", guided.FallbackTime));
            AddPropulsion(guided.LaunchSpeed, guided.Acceleration, guided.MaxSpeed, guided.TurnRate);
            lifetime = MathF.Min(lifetime ?? guided.MaxLifetime, guided.MaxLifetime);
        }
        else if (shot.TryComp<TargetSeekingComponent>(out var seeker, _factory))
        {
            var homing = seeker.DetectionRange > 0 && seeker.ScanArc > 0;
            Row(CardBox, "guidance", _loc.GetString(homing
                ? "vessel-reference-guidance-homing"
                : "vessel-reference-guidance-unguided"));
            if (homing)
            {
                Row(CardBox, "intercept", _loc.GetString($"vessel-reference-intercept-{seeker.TrackingAlgorithm}"));
                if (seeker.Tag is { } tag && _loc.TryGetString($"vessel-reference-target-{tag}", out var target))
                    Row(CardBox, "target", target);
                Row(CardBox, "seeker-range", Measure("meters", seeker.DetectionRange));
                Row(CardBox, "arc", Measure("degrees", seeker.ScanArc));
                Row(CardBox, "track-delay", Measure("seconds", seeker.TrackDelay));
            }
            AddPropulsion(seeker.LaunchSpeed, seeker.Acceleration, seeker.MaxSpeed, homing ? seeker.TurnRate : null);
        }

        if (lifetime is { } seconds)
            Row(CardBox, "lifetime", Measure("seconds", seconds));
    }

    private void AddPropulsion(float launchSpeed, float acceleration, float maxSpeed, Angle? turnRate)
    {
        Row(CardBox, "launch-speed", Measure("speed", launchSpeed));
        Row(CardBox, "acceleration", Measure("acceleration", acceleration));
        Row(CardBox, "max-speed", Measure("speed", maxSpeed));
        if (turnRate is { } rate)
            Row(CardBox, "turn-rate", Measure("angular-speed", rate.Degrees));
    }
}
