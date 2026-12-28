using Content.Client.Storage.Visualizers;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.SprayPainter;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.Client.SprayPainter;

public sealed partial class SprayPainterSystem
{
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private ISerializationManager _serialization = default!;

    private Dictionary<string, PaintFinish> _finishes = new();

    internal sealed record PaintFinish(RSI Rsi, EntityStorageVisualsComponent? Storage, List<PrototypeLayerData> Layers);

    internal PaintFinish? GetFinish(string id)
    {
        if (_finishes.TryGetValue(id, out var finish))
            return finish;

        if (!Proto.TryIndex<EntityPrototype>(id, out var proto)
            || !Proto.GetPrototypeData(proto).TryGetValue("Sprite", out var sprite)
            || !sprite.TryGet<ValueDataNode>("sprite", out var path)
            || !_resourceCache.TryGetResource<RSIResource>(SpriteSystem.TextureRoot / path.Value, out var resource)
            || !sprite.TryGet("layers", out var layers))
            return null;

        proto.TryComp<EntityStorageVisualsComponent>(out var storage, Factory);
        var data = _serialization.Read<List<PrototypeLayerData>>(layers, notNullableOverride: true);
        return _finishes[id] = new PaintFinish(resource.RSI, storage, data);
    }

    private void OnCanisterAppearance(Entity<GasCanisterComponent> ent, ref AppearanceChangeEvent args)
    {
        if (args.Sprite == null || !Appearance.TryGetData<string>(ent, SprayPaintVisuals.Style, out var id, args.Component)
            || GetFinish(id) is not { Layers: [{ State: { } state }, ..] } finish || args.Sprite.BaseRSI != finish.Rsi)
            return;

        _sprites.LayerSetRsiState((ent, args.Sprite), 0, state);
    }
}
