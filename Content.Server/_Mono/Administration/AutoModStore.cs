using System.IO;
using System.Text.Json;

namespace Content.Server._Mono.Administration;

internal static class AutoModStore
{
    public static AutoModSettings Load(string path, IEnumerable<string> words, out AutoModFilter filter)
    {
        var settings = JsonSerializer.Deserialize<AutoModSettings>(File.ReadAllText(path));
        filter = new AutoModFilter();
        if (settings == null || filter.Build(settings, words) != null)
            throw new InvalidDataException();

        return settings;
    }

    public static void Save(string path, AutoModSettings settings)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings));
        if (File.Exists(path))
            File.Replace(temp, path, path + ".bak");
        else
            File.Move(temp, path);
    }
}
