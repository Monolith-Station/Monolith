using Content.Server.NodeContainer.EntitySystems;
using Content.Shared._Mono.Plumbing;
using Content.Shared.Atmos;
using Content.Shared.Eye;
using Content.Shared.Hands;
using Content.Shared.Hands.Components;
using Content.Shared.NodeContainer;

namespace Content.Server._Mono.Plumbing;

public sealed partial class PlumbingConnectorSystem : EntitySystem
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedEyeSystem _eye = default!;

    private HashSet<EntityUid> _refreshEyes = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlumbingConnectorComponent, NodeGroupsRebuilt>(OnRebuilt);
        SubscribeLocalEvent<PlumbingConnectorComponent, EntityTerminatingEvent>(OnTerminating);
        SubscribeLocalEvent<PlumbingConnectorComponent, AnchorStateChangedEvent>(OnAnchor);
        SubscribeLocalEvent<RpldComponent, HandSelectedEvent>((_, _, args) => _refreshEyes.Add(args.User));
        SubscribeLocalEvent<RpldComponent, HandDeselectedEvent>((_, _, args) => _refreshEyes.Add(args.User));
        SubscribeLocalEvent<RpldComponent, GotUnequippedHandEvent>((_, _, args) => _refreshEyes.Add(args.User));
        SubscribeLocalEvent<HandsComponent, GetVisMaskEvent>(OnGetVisibility);
    }

    public override void Update(float frameTime)
    {
        if (_refreshEyes.Count == 0)
            return;

        foreach (var user in _refreshEyes)
            _eye.RefreshVisibilityMask(user);
        _refreshEyes.Clear();
    }

    private void OnGetVisibility(Entity<HandsComponent> ent, ref GetVisMaskEvent args)
    {
        if (HasComp<RpldComponent>(ent.Comp.ActiveHand?.HeldEntity))
            args.VisibilityMask |= (int) VisibilityFlags.Plumbing;
    }

    private void OnAnchor(Entity<PlumbingConnectorComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (!args.Anchored)
            _appearance.SetData(ent, PlumbingVisuals.Connections, PipeDirection.None);
    }

    private void OnTerminating(Entity<PlumbingConnectorComponent> ent, ref EntityTerminatingEvent args)
    {
        if (!TryComp<NodeContainerComponent>(ent, out var container))
            return;

        foreach (var node in container.Nodes.Values)
        {
            if (node is PlumbingNode port)
                port.Invalidate();
        }
    }

    private void OnRebuilt(Entity<PlumbingConnectorComponent> ent, ref NodeGroupsRebuilt args)
    {
        if (!TryComp<NodeContainerComponent>(ent, out var container) || TerminatingOrDeleted(ent))
            return;

        var xform = Transform(ent);
        var connected = PipeDirection.None;
        foreach (var node in container.Nodes.Values)
        {
            if (node is not PlumbingNode port)
                continue;

            foreach (var neighbor in port.ReachableNodes)
            {
                if (!neighbor.Deleting && TryComp(neighbor.Owner, out TransformComponent? other))
                    connected |= Angle.FromWorldVec(other.LocalPosition - xform.LocalPosition).GetCardinalDir().ToPipeDirection();
            }
        }

        _appearance.SetData(ent, PlumbingVisuals.Connections, connected);
    }
}
