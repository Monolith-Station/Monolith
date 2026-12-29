using System.Globalization;
using Robust.Packaging.AssetProcessing;
using YamlDotNet.RepresentationModel;

namespace Content.Packaging._Mono;

internal static class MapPreload
{
    private static HashSet<string> _structures = new(StringComparer.Ordinal)
    {
        "CableApcExtension", "CableApcExtensionUncuttable", "CableHV", "CableMV",
        "WallPlastitaniumOutpost", "WallReinforcedOutpost", "WallPlastitanium", "WallPlastitaniumDiagonalOutpost",
        "ReinforcedWindowOutpost", "ReinforcedWindowDiagonalOutpost", "Grille", "GrilleDiagonal",
        "Catwalk", "DarkCatwalkMono", "Railing", "RailingCornerSmall", "DisposalPipe", "DisposalBend",
        "GasPipeStraight", "GasPipeStraightAlt1", "GasPipeStraightAlt2", "GasPipeBend", "GasPipeBendAlt1",
        "GasPipeBendAlt2", "GasPipeTJunction", "GasPipeTJunctionAlt1", "GasPipeFourway", "GasPipeFourwayAlt1",
        "WallReinforcedDiagonalOutpost", "WindowReinforcedDirectional", "PlastitaniumWindowOutpost",
        "WhiteCatwalkMono", "CatwalkMono", "WallReinforcedIndestructible", "DisposalTrunk", "TableReinforced",
    };

    internal static void Inject(string contentDir, AssetPass pass)
    {
        if (File.Exists(Path.Combine(contentDir, "Resources", "Network", "MapTemplates.bin")))
            return;

        var dir = Path.Combine(contentDir, "Resources", "Maps", "_Mono", "Outpost");
        var catalog = new SortedDictionary<string, SortedDictionary<double, ulong>>(StringComparer.Ordinal);
        foreach (var name in new[] { "caelestinus_central.yml", "colonial.yml", "colossus_central.yml" })
        {
            var path = Path.Combine(dir, name);
            if (!File.Exists(path))
                continue;

            using var reader = File.OpenText(path);
            Collect(reader, catalog);
        }

        if (catalog.Count > 0)
            pass.InjectFileFromMemory("Network/MapTemplates.bin", Encode(catalog));
    }

    private static void Collect(TextReader reader, SortedDictionary<string, SortedDictionary<double, ulong>> catalog)
    {
        var yaml = new YamlStream();
        yaml.Load(reader);
        foreach (var group in (YamlSequenceNode)yaml.Documents[0].RootNode["entities"])
        {
            var proto = group["proto"].ToString();
            if (!_structures.Contains(proto))
                continue;

            if (!catalog.TryGetValue(proto, out var entries))
                entries = new SortedDictionary<double, ulong>();
            foreach (YamlMappingNode entity in (YamlSequenceNode)group["entities"])
            {
                if (!entity.Children.TryGetValue("components", out var nodes))
                    continue;

                foreach (YamlMappingNode comp in (YamlSequenceNode)nodes)
                {
                    if (comp["type"].ToString() != "Transform" || !comp.Children.TryGetValue("pos", out var position))
                        continue;

                    var xy = position.ToString().Split(',');
                    if (xy.Length != 2 || !TryTile(xy[0], out var x) || !TryTile(xy[1], out var y))
                        continue;

                    var angle = 0d;
                    if (comp.Children.TryGetValue("rot", out var rotation))
                    {
                        var text = rotation.ToString();
                        if (!text.EndsWith(" rad", StringComparison.Ordinal) ||
                            !double.TryParse(text.AsSpan(0, text.Length - 4), CultureInfo.InvariantCulture, out angle) ||
                            !double.IsFinite(angle))
                            continue;
                    }

                    entries[angle] = entries.GetValueOrDefault(angle) | (1UL << (x | (y << 3)));
                }
            }

            if (entries.Count > 0)
                catalog[proto] = entries;
        }
    }

    private static byte[] Encode(SortedDictionary<string, SortedDictionary<double, ulong>> catalog)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write((byte)1);
        foreach (var (prototype, entries) in catalog)
        {
            writer.Write(prototype);
            writer.Write(checked((ushort)entries.Count));
            foreach (var (rotation, tiles) in entries)
            {
                writer.Write(rotation);
                writer.Write(tiles);
            }
        }
        return bytes.ToArray();
    }

    private static bool TryTile(string text, out int tile)
    {
        tile = 0;
        if (!float.TryParse(text, CultureInfo.InvariantCulture, out var value) || !float.IsFinite(value) ||
            MathF.Floor(value) + 0.5f != value)
            return false;

        tile = (int)MathF.Floor(value) & 7;
        return true;
    }
}
