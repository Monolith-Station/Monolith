using Content.Shared.SprayPainter;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Serialization.TypeSerializers.Implementations;
using Robust.Shared.Utility;
using System.Linq;
using Robust.Shared.Graphics;

namespace Content.Client.SprayPainter;

public sealed partial class SprayPainterSystem : SharedSprayPainterSystem
{
    [Dependency] private IResourceCache _resourceCache = default!;

    public List<SprayPainterEntry> Entries { get; private set; } = new();

    // Mono
    protected override void CacheStyles()
    {
        base.CacheStyles();

        Entries.Clear();
        var groups = Groups.OrderByDescending(group => group.IconPriority).ToArray();
        foreach (var style in Styles)
        {
            Texture? preview = null;
            foreach (var group in groups)
            {
                if (!group.StylePaths.TryGetValue(style.Name, out var path)
                    || !_resourceCache.TryGetResource<RSIResource>(SpriteSpecifierSerializer.TextureRoot / new ResPath(path), out var resource)
                    || !resource.RSI.TryGetState("closed", out var icon))
                    continue;

                preview = icon.Frame0;
                break;
            }
            Entries.Add(new SprayPainterEntry(style.Name, preview));
        }
    }
}

public sealed class SprayPainterEntry
{
    public string Name;
    public Texture? Icon;

    public SprayPainterEntry(string name, Texture? icon)
    {
        Name = name;
        Icon = icon;
    }
}
