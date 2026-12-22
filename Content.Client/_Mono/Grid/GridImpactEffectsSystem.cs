using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.Grid;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Systems;
using Robust.Client.Graphics;

namespace Content.Client._Mono.Grid;

public sealed partial class GridImpactEffectsSystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private FixtureSystem _fixtures = default!;

    private GridImpactOverlay _overlay = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlay = new GridImpactOverlay();
        _overlays.AddOverlay(_overlay);
        SubscribeNetworkEvent<GridImpactEvent>(OnImpact);
        SubscribeNetworkEvent<ShieldContactsEvent>(OnContacts);
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay<GridImpactOverlay>();
        _overlay.Dispose();
        base.Shutdown();
    }

    private void OnImpact(GridImpactEvent ev)
    {
        if (TryGetEntity(ev.Grid, out var grid))
            _overlay.Add(grid.Value, ev.Kind, ev.Position, ev.Angle, ev.Strength, Color.White);
    }

    private void OnContacts(ShieldContactsEvent ev)
    {
        if (!TryGetEntity(ev.Shield, out var shield) || !TryComp(shield, out ShipShieldVisualsComponent? visuals) ||
            _fixtures.GetFixtureOrNull(shield.Value, "shield")?.Shape is not ChainShape chain)
            return;

        foreach (var contact in ev.Contacts)
        {
            var i = contact.Vertex;
            if (i >= chain.Count)
                continue;

            var tangent = chain.Vertices[i + 1] - chain.Vertices[i == 0 ? chain.Count - 1 : i - 1];
            var angle = MathF.Atan2(-tangent.X, tangent.Y);
            _overlay.Add(shield.Value, GridImpactKind.Shield, chain.Vertices[i], angle, contact.Strength / 255f, visuals.ShieldColor);
        }
    }
}
