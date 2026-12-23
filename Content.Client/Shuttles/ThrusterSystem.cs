using Content.Shared.Shuttles.Components;
using Robust.Client.GameObjects;

namespace Content.Client.Shuttles;

/// <summary>
/// Handles making a thruster visibly turn on/emit an exhaust plume according to its state.
/// </summary>
public sealed partial class ThrusterSystem : VisualizerSystem<ThrusterComponent> // Mono
{
    public override void Initialize()
    {
        base.Initialize();
        InitializeAudio();
        InitializeTransit();
    }

    protected override void OnAppearanceChange(EntityUid uid, ThrusterComponent comp, ref AppearanceChangeEvent args)
    {
        if (!AppearanceSystem.TryGetData<bool>(uid, ThrusterVisualState.State, out var state, args.Component))
            return;

        var firing = state && AppearanceSystem.TryGetData<bool>(uid, ThrusterVisualState.Thrusting, out var thrusting, args.Component) && thrusting; // Mono
        if (firing && AppearanceSystem.TryGetData<byte>(uid, ThrusterVisualState.BurnPitch, out var pitch, args.Component))
            _burns[uid] = pitch;
        else
            _burns.Remove(uid);

        if (args.Sprite == null)
            return;
        SetLayerVisible((uid, args.Sprite), ThrusterVisualLayers.ThrustOn, state);
        var transit = UpdateTransitAppearance(uid, comp, args.Component, args.Sprite);
        SetThrusting((uid, args.Sprite), firing || state && transit);
    }

    private void SetThrusting(Entity<SpriteComponent?> sprite, bool value)
    {
        SetLayerVisible(sprite, ThrusterVisualLayers.Thrusting, value);
        SetLayerVisible(sprite, ThrusterVisualLayers.ThrustingUnshaded, value);
    }

    private void SetLayerVisible(Entity<SpriteComponent?> sprite, ThrusterVisualLayers key, bool value)
    {
        if (SpriteSystem.TryGetLayer(sprite, key, out var layer, false))
            SpriteSystem.LayerSetVisible(layer, value);
    }
}

public enum ThrusterVisualLayers : byte
{
    Base,
    ThrustOn,
    Thrusting,
    ThrustingUnshaded,
}
