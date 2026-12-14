using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown;
using Content.Server._FarHorizons.StarSystem;
using Content.Server.Administration.Managers;
using Content.Server.Chat.Managers;
using Content.Server.GameTicking;
using Content.Shared._FarHorizons.StarSystem;
using Content.Shared._FarHorizons.StarSystem.Prototypes;
using Content.Shared._Mono.CCVar;
using Content.Shared.Chat;
using Content.Shared.GameTicking;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Log;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Content.Server._Mono.Planets;

public sealed partial class PlanetPersistenceSystem : EntitySystem
{
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private ILogManager _logManager = default!;
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IGameTiming _timing = default!;

    private static readonly ResPath Root = new("/persistence");
    private static readonly SoundSpecifier DefconSound = new SoundPathSpecifier("/Audio/_Mono/Effects/Alerts/psg_breach.ogg");

    private readonly Dictionary<string, (int Seed, ResPath? Folder)> _saves = new();
    private readonly Dictionary<string, TimeSpan> _lastSaves = new();
    private readonly Dictionary<string, TimeSpan> _nextSaveOverrides = new();
    private readonly HashSet<string> _finalSaves = new();
    private readonly Dictionary<string, TimeSpan> _pausedSaves = new();
    private ISawmill _sawmill = default!;
    private DateTime? _roundStartedAt;
    private bool _persistPlanets;
    private TimeSpan _saveInterval;
    private TimeSpan _roundStartTime;
    private bool _roundEnded;
    private PendingSave? _pendingSave;

    private sealed record PendingSave(Task Write, PlanetTypePrototype Planet, int Seed, ResPath Folder,
        bool Final, TimeSpan? Interval);

    public override void Initialize()
    {
        _sawmill = _logManager.GetSawmill("persistence::planet");
        Subs.CVar(_cfg, MonoCVars.PersistPlanets, enabled =>
        {
            _persistPlanets = enabled;
            PanelChanged?.Invoke();
        }, true);
        Subs.CVar(_cfg, MonoCVars.PlanetPersistInterval, minutes =>
        {
            _saveInterval = TimeSpan.FromMinutes(minutes);
            PanelChanged?.Invoke();
        }, true);
        SubscribeLocalEvent<StarSystemPlanetsLoadedEvent>(_ => PanelChanged?.Invoke());
        SubscribeLocalEvent<PlanetMapGenerationComponent, EntityTerminatingEvent>(OnSurfaceTerminating);
        SubscribeLocalEvent<RoundStartedEvent>(OnRoundStarted);
        SubscribeLocalEvent<RoundEndedEvent>(OnRoundEnded);
        SubscribeLocalEvent<RoundRestartingEvent>(_ => SaveFinalPlanets());
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundCleanup);
    }

    private static bool CanPersist(PlanetTypePrototype planet) =>
        planet.Surface != null && planet.Persistence != PlanetPersistenceMode.None;

    public IReadOnlyList<PlanetTypePrototype> GetLoadedPlanets()
    {
        var loaded = new Dictionary<string, PlanetTypePrototype>();
        var planets = AllEntityQuery<PlanetBodyComponent>();
        while (planets.MoveNext(out var uid, out var body))
        {
            if (!TerminatingOrDeleted(uid) && _prototypes.TryIndex(body.Type, out var planet))
                loaded.TryAdd(planet.ID, planet);
        }

        return loaded.Values.ToArray();
    }

    public int? GetSeed(PlanetTypePrototype planet)
    {
        if (!CanPersist(planet))
            return null;

        if (!_saves.TryGetValue(planet.ID, out var save))
            _saves.Add(planet.ID, save = LoadSave(planet.ID) ?? (_random.Next(), null));

        return save.Seed;
    }

    private void OnRoundStarted(RoundStartedEvent ev)
    {
        _roundStartedAt = DateTime.UtcNow;
        _roundStartTime = _timing.CurTime;
        PanelChanged?.Invoke();
    }

    private void OnRoundEnded(RoundEndedEvent ev)
    {
        if (ev.RoundId != _ticker.RoundId)
            return;

        _roundEnded = true;
        SaveFinalPlanets();
        PanelChanged?.Invoke();
    }

    private void OnRoundCleanup(RoundRestartCleanupEvent ev)
    {
        CompleteSave(wait: true);
        _roundStartedAt = null;
        _roundEnded = false;
        _saves.Clear();
        _lastSaves.Clear();
        _nextSaveOverrides.Clear();
        _finalSaves.Clear();
        PanelChanged?.Invoke();
    }

    public override void Update(float frameTime)
    {
        CompleteSave();
        if (_pendingSave == null && _persistPlanets && !_roundEnded && _roundStartedAt is { } startedAt &&
            (_nextSaveOverrides.Count > 0 || _saveInterval > TimeSpan.Zero &&
                _timing.CurTime - _roundStartTime >= _saveInterval))
            SavePlanets(startedAt, _ticker.RoundId, final: false);
    }

    public override void Shutdown()
    {
        CompleteSave(wait: true);
        base.Shutdown();
    }

    private void SaveFinalPlanets()
    {
        CompleteSave(wait: true);
        if (_persistPlanets && _roundStartedAt is { } startedAt)
            SavePlanets(startedAt, _ticker.RoundId, final: true);
    }

    private (int Seed, ResPath? Folder)? LoadSave(string planetId)
    {
        var data = _resources.UserData;
        if (!ResPath.IsValidFilename(planetId))
            return null;

        var planetFolder = Root / planetId;
        try
        {
            if (!data.IsDir(planetFolder))
                return null;

            if (data.RootDir is { } root)
            {
                foreach (var entry in data.DirectoryEntries(planetFolder).Where(n => n.EndsWith(".previous", StringComparison.Ordinal)).ToArray())
                {
                    var name = entry[..^".previous".Length];
                    if (!TryGetRoundId(name, out _) || !data.IsDir(planetFolder / entry) || data.IsDir(planetFolder / name))
                        continue;
                    try
                    {
                        Directory.Move(Path.Join(root, (planetFolder / entry).ToRelativeSystemPath()),
                            Path.Join(root, (planetFolder / name).ToRelativeSystemPath()));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        _sawmill.Warning($"Could not restore {planetFolder / entry}: {e.Message}");
                    }
                }
            }

            foreach (var entry in data.DirectoryEntries(planetFolder).OrderByDescending(name => name, StringComparer.Ordinal))
            {
                if (!TryGetRoundId(entry, out _))
                    continue;

                var path = planetFolder / entry / "metadata.yml";
                if (!data.Exists(path))
                    continue;

                try
                {
                    using var reader = new StreamReader(data.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read));
                    var yaml = new YamlStream();
                    yaml.Load(reader);
                    if (yaml.Documents.Count == 1 && yaml.Documents[0].RootNode is YamlMappingNode mapping &&
                        mapping.Children.TryGetValue(new YamlScalarNode("seed"), out var node) &&
                        node is YamlScalarNode scalar &&
                        int.TryParse(scalar.Value, CultureInfo.InvariantCulture, out var seed))
                    {
                        return (seed, path.Directory);
                    }

                    _sawmill.Warning($"Invalid planet seed metadata at {path}.");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or YamlException)
                {
                    _sawmill.Warning($"Could not read planet metadata at {path}: {e.Message}");
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _sawmill.Warning($"Could not list planet saves in {planetFolder}: {e.Message}");
        }

        return null;
    }

    private bool SavePlanets(DateTime startedAt, int roundId, bool final, string? onlyPlanet = null, TimeSpan? overrideInterval = null)
    {
        if (_pendingSave != null)
            return false;

        var planets = AllEntityQuery<PlanetBodyComponent>();
        while (planets.MoveNext(out var body))
        {
            var id = body.Type.Id;
            if (_pausedSaves.ContainsKey(id) || onlyPlanet != null && id != onlyPlanet || final && _finalSaves.Contains(id))
                continue;

            if (!final && onlyPlanet == null &&
                (NextSaveAt(id) is not { } due || _timing.CurTime < due))
                continue;

            if (body.SurfaceNetwork is not { } network || TerminatingOrDeleted(network) ||
                !TryComp<PlanetMapGenerationComponent>(network, out var generation) ||
                !_prototypes.TryIndex(body.Type, out var planet) || !CanPersist(planet))
                continue;

            var saved = SavePlanet(planet, generation, startedAt, roundId, final, overrideInterval);
            if (final)
                CompleteSave(wait: true);
            else
            {
                if (!saved && onlyPlanet == null)
                    _lastSaves[id] = _timing.CurTime;
                return saved;
            }
        }

        return false;
    }

    public bool ForceSave(string planetId, int? nextSaveMinutes) =>
        _persistPlanets && !_roundEnded && _roundStartedAt is { } startedAt &&
        nextSaveMinutes is null or > 0 &&
        SavePlanets(startedAt, _ticker.RoundId, final: false, onlyPlanet: planetId,
            overrideInterval: nextSaveMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null);

    public string DeleteRound(string planetId, int roundId, bool confirm)
    {
        if (!ResPath.IsValidFilename(planetId) || roundId < 0)
            return Loc.GetString("planet-save-delete-not-found");

        var data = _resources.UserData;
        var planetFolder = Root / planetId;
        try
        {
            if (!data.IsDir(planetFolder))
                return Loc.GetString("planet-save-delete-not-found");

            var matches = data.DirectoryEntries(planetFolder).Where(name =>
                TryGetRoundId(name, out var savedRound) && savedRound == roundId &&
                data.IsDir(planetFolder / name)).ToArray();
            if (matches.Length == 0)
                return Loc.GetString("planet-save-delete-not-found");
            if (matches.Length > 1)
                return Loc.GetString("planet-save-delete-ambiguous");

            return DeleteSave(planetId, matches[0], confirm) ??
                Loc.GetString("planet-save-delete-ok", ("folder", (planetFolder / matches[0]).ToString()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _sawmill.Error($"Could not delete save for {planetId}, round {roundId}: {e}");
            return Loc.GetString("planet-save-delete-failed");
        }
    }

    private string? DeleteSave(string planetId, string name, bool confirm, ICommonSession? admin = null)
    {
        var folder = Root / planetId / name;
        if (_pendingSave?.Planet.ID == planetId)
            return Loc.GetString("planet-save-delete-busy");
        if (!confirm)
            return Loc.GetString("planet-save-delete-confirm", ("folder", folder.ToString()));

        DeletePublishedFolder(_resources.UserData, folder);
        if (_saves.TryGetValue(planetId, out var cached) && cached.Folder == folder)
            _saves.Remove(planetId);
        if (admin != null && TryGetRoundId(name, out var round))
            _chat.SendAdminAnnouncement(Loc.GetString("persistence-panel-delete-admin",
                ("admin", admin.Name), ("planet", planetId), ("round", round)));
        PanelChanged?.Invoke();
        return null;
    }

    internal static void DeletePublishedFolder(IWritableDirProvider data, ResPath folder)
    {
        // Otherwise recovery can resurrect a pruned or explicitly deleted save.
        data.Delete(folder.WithName(folder.Filename + ".previous"));
        data.Delete(folder);
    }

    private static string RoundFolder(DateTime startedAt, int roundId) =>
        FormattableString.Invariant($"{startedAt:yyyyMMddTHHmmssfffffffZ}-{roundId}");

    private static bool TryGetRoundId(string folderName, out int roundId)
    {
        roundId = default;
        var separator = folderName.LastIndexOf('-');
        return separator > 0 &&
               DateTime.TryParseExact(folderName.AsSpan(0, separator), "yyyyMMddTHHmmssfffffff'Z'",
                   CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
               int.TryParse(folderName.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out roundId);
    }

    private bool SavePlanet(PlanetTypePrototype planet, PlanetMapGenerationComponent generation, DateTime startedAt, int roundId, bool final, TimeSpan? interval)
    {
        if (!ResPath.IsValidFilename(planet.ID))
        {
            _sawmill.Warning($"Planet ID {planet.ID} is not a valid persistence directory name.");
            return false;
        }

        var data = _resources.UserData;
        var folder = Root / planet.ID / RoundFolder(startedAt, roundId);
        try
        {
            var stack = planet.Persistence is PlanetPersistenceMode.Semi or PlanetPersistenceMode.Full
                ? SnapshotStack(planet, generation) : null;
            var metadata = new MappingDataNode
            {
                { "roundId", roundId.ToString(CultureInfo.InvariantCulture) },
                { "planetId", planet.ID },
                { "persistence", planet.Persistence.ToString() },
                { "seed", generation.Seed.ToString(CultureInfo.InvariantCulture) },
                { "savedAt", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) },
                { "final", final ? "true" : "false" },
            };

            Task write;
            if (data.RootDir is { } root)
            {
                // only detached nodes and disk paths cross the thread boundary
                var target = Path.Join(root, folder.ToRelativeSystemPath());
                write = Task.Run(() => WriteSnapshot(target, stack, metadata));
            }
            else
            {
                data.CreateDir(folder);
                if (stack != null)
                {
                    data.CreateDir(folder / "map");
                    WriteYaml(StackPath(folder), new YamlDocument(stack.ToYamlNode()));
                }
                WriteYaml(folder / "metadata.yml", new YamlDocument(metadata.ToYamlNode()));
                write = Task.CompletedTask;
            }

            _pendingSave = new(write, planet, generation.Seed, folder, final, interval);
            PanelChanged?.Invoke();
            return true;
        }
        catch (Exception e)
        {
            _sawmill.Error($"Could not snapshot planet {planet.ID}: {e}");
            AlertAdmins("planet-save-failed-admin", planet.ID);
            return false;
        }
    }

    private void CompleteSave(bool wait = false)
    {
        if (_pendingSave is not { } save || !wait && !save.Write.IsCompleted)
            return;

        _pendingSave = null;
        try
        {
            save.Write.GetAwaiter().GetResult();
            _saves[save.Planet.ID] = (save.Seed, save.Folder);
            _lastSaves[save.Planet.ID] = _timing.CurTime;
            if (save.Interval is { } interval)
                _nextSaveOverrides[save.Planet.ID] = interval;
            else
                _nextSaveOverrides.Remove(save.Planet.ID);
            if (save.Final)
                _finalSaves.Add(save.Planet.ID);

            var max = save.Planet.Persistence == PlanetPersistenceMode.Terrain
                ? 1 : Math.Max(1, _cfg.GetCVar(MonoCVars.PlanetMaxSaves));
            PruneSaves(save.Planet.ID, save.Folder, save.Seed, max);
#if DEBUG
            AnnounceSave(save.Planet.Name, save.Final ? TimeSpan.Zero : save.Interval ?? _saveInterval);
#endif
        }
        catch (Exception e)
        {
            _lastSaves[save.Planet.ID] = _timing.CurTime;
            _sawmill.Error($"Could not write planet {save.Planet.ID}: {e}");
            AlertAdmins("planet-save-failed-admin", save.Planet.ID);
        }

        PanelChanged?.Invoke();
    }

    internal static void WriteSnapshot(string folder, MappingDataNode? stack, MappingDataNode metadata)
    {
        var pending = folder + ".pending";
        var previous = folder + ".previous";
        if (!Directory.Exists(folder) && Directory.Exists(previous))
            Directory.Move(previous, folder);
        if (Directory.Exists(pending))
            Directory.Delete(pending, recursive: true);
        Directory.CreateDirectory(pending);
        try
        {
            if (stack != null)
            {
                var map = Path.Join(pending, "map");
                Directory.CreateDirectory(map);
                Write(Path.Join(map, "stack.yml"), stack);
            }
            Write(Path.Join(pending, "metadata.yml"), metadata);

            if (Directory.Exists(previous))
                Directory.Delete(previous, recursive: true);
            if (Directory.Exists(folder))
                Directory.Move(folder, previous);
            try
            {
                Directory.Move(pending, folder);
            }
            catch
            {
                if (!Directory.Exists(folder) && Directory.Exists(previous))
                    Directory.Move(previous, folder);
                throw;
            }
            if (Directory.Exists(previous))
                Directory.Delete(previous, recursive: true);
        }
        finally
        {
            if (Directory.Exists(pending))
                Directory.Delete(pending, recursive: true);
        }

        static void Write(string path, DataNode node)
        {
            using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using (var writer = new StreamWriter(file, leaveOpen: true))
                new YamlStream(new YamlDocument(node.ToYamlNode())).Save(new YamlMappingFix(new Emitter(writer)), assignAnchors: false);
            file.Flush(flushToDisk: true);
        }
    }

    private void PruneSaves(string planetId, ResPath current, int seed, int maxSaves)
    {
        var data = _resources.UserData;
        var planetFolder = current.Directory;
        try
        {
            var expired = data.DirectoryEntries(planetFolder)
                .Where(name => TryGetRoundId(name, out _))
                .OrderByDescending(name => name, StringComparer.Ordinal)
                .Select(name => planetFolder / name)
                .Where(folder => folder != current && data.IsDir(folder) && data.Exists(folder / "metadata.yml"))
                .Skip(maxSaves - 1)
                .ToArray();

            foreach (var folder in expired)
            {
                try
                {
                    DeletePublishedFolder(data, folder);
                    if (_saves.TryGetValue(planetId, out var cached) && cached.Folder == folder)
                        _saves[planetId] = (seed, current);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    _sawmill.Warning($"Could not prune planet save at {folder}: {e.Message}");
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _sawmill.Warning($"Could not list planet saves for retention in {planetFolder}: {e.Message}");
        }
    }

#if DEBUG
    private void AnnounceSave(string planetName, TimeSpan interval)
    {
        var next = interval <= TimeSpan.Zero
            ? Loc.GetString("planet-save-next-none")
            : interval.TotalDays >= 1
                ? Loc.GetString("planet-save-next-days", ("count", interval.Days))
                : interval.TotalHours >= 1
                    ? Loc.GetString("planet-save-next-hours", ("count", interval.Hours))
                    : Loc.GetString("planet-save-next-minutes", ("count", interval.Minutes));
        var message = Loc.GetString("planet-save-success-admin", ("planet", planetName), ("next", next));
        var wrapped = Loc.GetString("chat-manager-send-admin-announcement-wrap-message",
            ("adminChannelName", Loc.GetString("chat-manager-admin-channel-name")),
            ("message", FormattedMessage.EscapeText(message)));
        _chat.ChatMessageToMany(ChatChannel.Admin, message, wrapped, EntityUid.Invalid, false, false,
            _admins.ActiveAdmins.Select(admin => admin.Channel), Color.LimeGreen);
    }
#endif

    public void AlertAdmins(string locId, string planetId)
    {
        var message = Loc.GetString(locId, ("planet", planetId));
        var recipients = Filter.Empty();
        foreach (var admin in _admins.AllAdmins)
        {
            recipients.AddPlayer(admin);
            if (_admins.IsAdmin(admin))
                _chat.SendAdminAnnouncementMessage(admin, message);
            else
                _chat.DispatchServerMessage(admin, message, suppressLog: true);
        }

        _audio.PlayGlobal(DefconSound, recipients, false);
    }

    private void WriteYaml(ResPath path, YamlDocument document)
    {
        var data = _resources.UserData;
        var rootDir = data.RootDir;
        var target = rootDir == null ? path : path.WithName(path.Filename + ".tmp");
        using (var writer = new StreamWriter(data.Open(target, FileMode.Create, FileAccess.Write, FileShare.None)))
            new YamlStream(document).Save(new YamlMappingFix(new Emitter(writer)), assignAnchors: false);

        if (rootDir != null)
            File.Move(Path.Join(rootDir, target.ToRelativeSystemPath()), Path.Join(rootDir, path.ToRelativeSystemPath()), overwrite: true);
    }
}
