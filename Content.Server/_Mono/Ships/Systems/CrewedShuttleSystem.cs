using Content.Server.Shuttles.Components;
using Content.Shared._Mono.FireControl;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Shuttles.Components;
using Content.Shared.Tag;
using Robust.Server.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Ships.Systems;

/// <summary>
/// This handles ensuring a crewed shuttle is only piloted and gunned by two separate people.
/// </summary>
public sealed partial class CrewedShuttleSystem : EntitySystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private TagSystem _tags = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private static readonly ProtoId<TagPrototype> CrewedShuttleTag = "CrewedShuttle";

    internal bool RequiresCrew(EntityUid grid)
    {
        if (HasComp<CrewedShuttleComponent>(grid) || _tags.HasTag(grid, CrewedShuttleTag))
            return true;

        return TryComp<VesselComponent>(grid, out var vessel)
            && _prototypes.TryIndex(vessel.VesselId, out var prototype)
            && (prototype.RequireCrew || prototype.Classes.Contains(VesselClass.Capital) ||
                prototype.Tags.Contains(CrewedShuttleTag));
    }

    internal bool AllowsSharedGunnery(EntityUid? grid) => grid is { } uid && !RequiresCrew(uid);

    private bool AnyConsoleActiveByPlayer<T>(EntityUid? grid, Enum key, EntityUid actor) where T : IComponent
    {
        if (grid is not { } shuttle || HasComp<AdvancedPilotComponent>(actor) || !RequiresCrew(shuttle))
            return false;

        var query = EntityQueryEnumerator<T>();

        while (query.MoveNext(out var uid, out _))
        {
            if (Transform(uid).GridUid != shuttle)
                continue;

            if (!TryComp<UserInterfaceComponent>(uid, out var ui))
                continue;

            var result = _ui.IsUiOpen((uid, ui), key, actor);

            if (result)
                return true;
        }

        return false;
    }

    public bool AnyGunneryConsoleActiveByPlayer(EntityUid? shuttle, EntityUid actor)
    {
        return AnyConsoleActiveByPlayer<FireControlConsoleComponent>(shuttle, FireControlConsoleUiKey.Key, actor);
    }

    public bool AnyShuttleConsoleActiveByPlayer(EntityUid? shuttle, EntityUid actor)
    {
        return AnyConsoleActiveByPlayer<ShuttleConsoleComponent>(shuttle, ShuttleConsoleUiKey.Key, actor);
    }
}
