using System.Numerics;
using Content.Client.Administration.Components;
using Robust.Client.GameObjects;
using Robust.Shared.GameStates; // Mono

namespace Content.Client.Administration.Systems;

// Mono
public sealed partial class KillSignSystem : EntitySystem
{
    public override void Initialize()
    {
        SubscribeLocalEvent<KillSignComponent, ComponentHandleState>(OnSignState);
        SubscribeLocalEvent<KillSignComponent, ComponentStartup>(KillSignAdded);
        SubscribeLocalEvent<KillSignComponent, ComponentShutdown>(KillSignRemoved);
    }

    private void KillSignRemoved(EntityUid uid, KillSignComponent component, ComponentShutdown args)
    {
        if (!TryComp<SpriteComponent>(uid, out var sprite))
            return;

        _sprites.RemoveLayer((uid, sprite), KillSignKey.Key, false);
    }

    private void KillSignAdded(EntityUid uid, KillSignComponent component, ComponentStartup args)
    {
        if (!TryComp<SpriteComponent>(uid, out var sprite))
            return;

        if (_sprites.LayerMapTryGet((uid, sprite), KillSignKey.Key, out _, false))
            return;

        var adj = _sprites.GetLocalBounds((uid, sprite)).Height / 2 + ((1.0f/32) * 6.0f);
        var layer = _sprites.AddLayer((uid, sprite), GetSignSprite(component.Sign));
        _sprites.LayerMapSet((uid, sprite), KillSignKey.Key, layer);
        _sprites.LayerSetOffset((uid, sprite), layer, new Vector2(0.0f, adj));
        sprite.LayerSetShader(layer, "unshaded");
    }

    private enum KillSignKey
    {
        Key,
    }
}
