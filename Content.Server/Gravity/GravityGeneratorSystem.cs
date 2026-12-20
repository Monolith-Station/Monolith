using Content.Server._CE.ZLevels.Core; // pzn: gravgen load readout
using Content.Server.Emp; // Frontier: Upstream - #28984
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared.Examine; // pzn: mass limit examine
using Content.Shared.Gravity;

namespace Content.Server.Gravity;

public sealed partial class GravityGeneratorSystem : EntitySystem
{
    [Dependency] private GravitySystem _gravitySystem = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;
    [Dependency] private CEZLevelsSystem _zLevels = default!; // pzn: gravgen load readout

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<GravityGeneratorComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<GravityGeneratorComponent, EntParentChangedMessage>(OnParentChanged);
        SubscribeLocalEvent<GravityGeneratorComponent, ChargedMachineActivatedEvent>(OnActivated);
        SubscribeLocalEvent<GravityGeneratorComponent, ChargedMachineDeactivatedEvent>(OnDeactivated);
        // SubscribeLocalEvent<GravityGeneratorComponent, EmpPulseEvent>(OnEmpPulse); // Frontier: Upstream - #28984
        SubscribeLocalEvent<GravityGeneratorComponent, ExaminedEvent>(OnExamined); // pzn: mass limit
    }

    // pzn: state the rated mass capacity so people know why their brick fell out of the sky
    private void OnExamined(Entity<GravityGeneratorComponent> ent, ref ExaminedEvent args)
    {
        if (ent.Comp.MaxHandledMass == 0f)
            return;

        using var group = args.PushGroup(nameof(GravityGeneratorComponent));
        if (ent.Comp.MaxHandledMass > 0f)
        {
            // raw physics mass ("kilograms"). Yes, a tile is 0.5 of these.
            // Players can do the math themselves. Fuck you guys.
            args.PushMarkup(Loc.GetString("gravity-generator-examine-max-mass",
                ("mass", MathF.Floor(ent.Comp.MaxHandledMass))));
        }

        // will it lift
        if (!ent.Comp.GravityActive || Transform(ent).GridUid is not { } grid)
            return;

        var (mass, capacity) = _zLevels.GetShipLift(grid);
        var docked = _zLevels.TryGetClusterLift(grid, out var totalMass, out var totalCapacity);
        if (docked)
            args.PushMarkup(LoadText("gravity-generator-examine-load-docked", totalMass, totalCapacity));

        args.PushMarkup(LoadText("gravity-generator-examine-load", mass, capacity));
        if (mass >= 2f * capacity || totalMass >= 2f * totalCapacity)
            args.PushMarkup(Loc.GetString("gravity-generator-examine-duned", ("docked", docked)));
        else
            args.PushMarkup(Loc.GetString(mass > capacity || totalMass > totalCapacity
                ? "gravity-generator-examine-overloaded" : "gravity-generator-examine-fine"));
    }

    private string LoadText(string key, float mass, float capacity)
    {
        var fraction = $"{MathF.Ceiling(mass):0} / {MathF.Floor(capacity):0}";
        return Loc.GetString(key, ("fraction", fraction), ("color", LoadColor(capacity > 0f ? mass / capacity * 100f : 100f)));
    }

    private static string LoadColor(float percent)
    {
        var t = Math.Clamp(percent / 100f, 0f, 1f);
        var color = t < 0.5f
            ? Color.InterpolateBetween(Color.FromHex("#3fb54a"), Color.FromHex("#e6d227"), t * 2f)
            : Color.InterpolateBetween(Color.FromHex("#e6d227"), Color.FromHex("#d43d3d"), (t - 0.5f) * 2f);
        return color.ToHex();
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var query = EntityQueryEnumerator<GravityGeneratorComponent, PowerChargeComponent>();
        while (query.MoveNext(out var uid, out var grav, out var charge))
        {
            if (!_lights.TryGetLight(uid, out var pointLight))
                continue;

            _lights.SetEnabled(uid, charge.Charge > 0, pointLight);
            _lights.SetRadius(uid, MathHelper.Lerp(grav.LightRadiusMin, grav.LightRadiusMax, charge.Charge),
                pointLight);
        }
    }

    private void OnStartup(Entity<GravityGeneratorComponent> ent, ref ComponentStartup args)
    {
        if (TryComp<PowerChargeComponent>(ent, out var charge) && charge.Active)
            ActivateGravity(ent);
    }

    private void OnActivated(Entity<GravityGeneratorComponent> ent, ref ChargedMachineActivatedEvent args) =>
        ActivateGravity(ent);

    private void ActivateGravity(Entity<GravityGeneratorComponent> ent)
    {
        ent.Comp.GravityActive = true;

        var xform = Transform(ent);

        if (TryComp(xform.ParentUid, out GravityComponent? gravity))
        {
            _gravitySystem.EnableGravity(xform.ParentUid, gravity);
        }
    }

    private void OnDeactivated(Entity<GravityGeneratorComponent> ent, ref ChargedMachineDeactivatedEvent args)
    {
        ent.Comp.GravityActive = false;

        var xform = Transform(ent);

        if (TryComp(xform.ParentUid, out GravityComponent? gravity))
        {
            _gravitySystem.RefreshGravity(xform.ParentUid, gravity);
        }
    }

    private void OnParentChanged(EntityUid uid, GravityGeneratorComponent component, ref EntParentChangedMessage args)
    {
        if (component.GravityActive && TryComp(args.OldParent, out GravityComponent? gravity))
        {
            _gravitySystem.RefreshGravity(args.OldParent.Value, gravity);
        }
    }
}
