using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Content.Server._Mono.Radio;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Server.Chat.Managers;
using Content.Shared._Mono.Administration;
using Content.Shared._Mono.Radio;
using Content.Shared.Database;
using Robust.Shared.ContentPack;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Administration;

public sealed partial class AutoModSystem : EntitySystem
{
    [Dependency] private HeadsetPunishmentSystem _headsets = default!;
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IAdminLogManager _logs = default!;
    [Dependency] private IBanManager _bans = default!;
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private IResourceManager _resources = default!;

    private AutoModSettings _settings = default!;
    private AutoModFilter _filter = new();
    private int _revision;
    private string? _path;
    private string? _loadError;
    private HashSet<NetUserId> _pendingBans = [];
    internal event Action? RulesChanged;

    public override void Initialize()
    {
        base.Initialize();
        _headsets.WordsChanged += Rebuild;
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(args =>
        {
            if (args.WasModified<HeadsetPunishmentPrototype>())
                Rebuild();
        });
        _settings = new AutoModSettings(new AutoModRule("", false, AutoModAction.PermanentBan, 0,
            Loc.GetString("automod-default-reason")), [], []);
        if (_resources.UserData.RootDir is { } dir)
            _path = Path.Combine(dir, "automod.json");

        if (File.Exists(_path))
        {
            if (TryLoad(_path))
                return;

            _loadError = "automod-backup";
            if (TryLoad(_path + ".bak"))
                return;

            _loadError = "automod-load-error";
            _settings = _settings with
            {
                Defaults = _settings.Defaults with { Action = AutoModAction.Block, Reason = Loc.GetString("automod-blocked") },
            };
        }

        Rebuild();
    }

    private bool TryLoad(string path)
    {
        try
        {
            var settings = AutoModStore.Load(path, _headsets.ActiveWords(), out var filter);
            Apply(settings, filter);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Couldn't load {Path.GetFileName(path)} ({ex.GetType().Name}). Repair automod.json and restart.");
            return false;
        }
    }

    public override void Shutdown()
    {
        _headsets.WordsChanged -= Rebuild;
        base.Shutdown();
    }

    private void Rebuild()
    {
        var filter = new AutoModFilter();
        if (filter.Build(_settings, _headsets.ActiveWords()) is { } error)
        {
            Log.Error($"Couldn't refresh AutoMod rules: {error}");
            return;
        }

        Apply(_settings, filter);
    }

    private void Apply(AutoModSettings settings, AutoModFilter filter)
    {
        _settings = settings;
        _filter = filter;
        _headsets.DisabledWords.Clear();
        foreach (var rule in filter.Rules)
        {
            if (!rule.Regex && rule.Action == AutoModAction.Disabled)
                _headsets.DisabledWords.Add(rule.Pattern);
        }

        _revision++;
        RulesChanged?.Invoke();
    }

    public bool Blocked(ICommonSession player, string message, string? original = null)
    {
        if (_admins.IsAdmin(player, includeDeAdmin: true))
            return false;
        if (!player.Channel.IsConnected || _pendingBans.Contains(player.UserId))
            return true;
        if (!_admins.IsAdminDataLoaded(player))
        {
            _chat.DispatchServerMessage(player, Loc.GetString("automod-loading"), suppressLog: true);
            return true;
        }

        AutoModRule? rule;
        try
        {
            rule = _filter.Match(message, original);
        }
        catch (RegexMatchTimeoutException)
        {
            Log.Warning("AutoMod regex timed out. Dropped the message without punishing the sender.");
            return true;
        }

        if (rule == null)
            return false;

        _logs.Add(LogType.Chat, LogImpact.High, $"AutoMod: {rule.Action} for {player:Player}: {original ?? message}");
        switch (rule.Action)
        {
            case AutoModAction.Block:
                _chat.DispatchServerMessage(player, rule.Reason, suppressLog: true);
                break;
            case AutoModAction.Kick:
                player.Channel.Disconnect(rule.Reason);
                break;
            case AutoModAction.TemporaryBan:
            case AutoModAction.PermanentBan:
                Ban(player, rule);
                break;
        }

        return true;
    }

    private async void Ban(ICommonSession player, AutoModRule rule)
    {
        _pendingBans.Add(player.UserId);
        try
        {
            await _bans.CreateServerBanAsync(player.UserId, player.Name, null, null, null, rule.Minutes,
                NoteSeverity.High, rule.Reason);
        }
        catch (Exception ex)
        {
            Log.Error($"AutoMod ban failed for {player.UserId} ({ex.GetType().Name}).");
            _chat.SendAdminAlert(Loc.GetString("automod-ban-error", ("player", player.Name)));
            if (player.Channel.IsConnected)
                player.Channel.Disconnect(rule.Reason);
        }
        finally
        {
            _pendingBans.Remove(player.UserId);
        }
    }

    internal AutoModState State(string? error) => new()
    {
        Revision = _revision,
        Rules = _filter.Rules,
        HeadsetCount = _filter.HeadsetCount,
        Error = _loadError ?? error,
        ReadOnly = _loadError != null,
    };

    internal string? Edit(ICommonSession player, AutoModEdit edit)
    {
        if (_loadError != null || _path == null)
            return "automod-save-error";
        if (edit.Revision != _revision)
            return "automod-stale";

        var index = edit.Index;
        var rule = edit.Rule;
        if (index < 0 || index > _filter.Rules.Length || rule is { Pattern: null } or { Reason: null })
            return "automod-invalid";

        var next = _settings;
        if (index == 0)
        {
            if (rule == null)
                return "automod-invalid";
            next = next with { Defaults = rule };
        }
        else if (index <= _filter.HeadsetCount)
        {
            var word = _filter.Rules[index].Pattern;
            if (rule == null || rule.Pattern != word || rule.Regex)
                return "automod-invalid";

            var overrides = next.HeadsetOverrides.Where(r => !word.Equals(r.Pattern, StringComparison.OrdinalIgnoreCase)).ToList();
            if (rule.Action != AutoModAction.Default || rule.Reason.Length != 0)
                overrides.Add(rule);
            next = next with { HeadsetOverrides = overrides.ToArray() };
        }
        else
        {
            if (rule is { Regex: false })
            {
                for (var i = 1; i <= _filter.HeadsetCount; i++)
                {
                    if (rule.Pattern.Equals(_filter.Rules[i].Pattern, StringComparison.OrdinalIgnoreCase))
                        return "automod-duplicate";
                }
            }

            var custom = next.Custom.ToList();
            var offset = index - _filter.HeadsetCount - 1;
            if (offset < custom.Count)
                custom.RemoveAt(offset);
            else if (rule == null)
                return "automod-invalid";
            if (rule != null)
                custom.Insert(offset, rule);
            next = next with { Custom = custom.ToArray() };
        }

        var filter = new AutoModFilter();
        if (filter.Build(next, _headsets.ActiveWords()) is { } error)
            return error;

        try
        {
            AutoModStore.Save(_path, next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Couldn't save automod.json ({ex.GetType().Name}).");
            return "automod-save-error";
        }

        Apply(next, filter);
        var action = rule == null ? "deleted" : rule.Action.ToString();
        _logs.Add(LogType.AdminCommands, LogImpact.High, $"{player:Player} changed AutoMod rule {index}: {action}");
        return null;
    }
}
