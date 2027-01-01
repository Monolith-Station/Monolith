using System.Linq;
using System.Text.RegularExpressions;
using Content.Server._Mono.Radio;
using Content.Shared._Mono.Administration;

namespace Content.Server._Mono.Administration;

internal sealed record AutoModSettings(AutoModRule Defaults, AutoModRule[] HeadsetOverrides, AutoModRule[] Custom);

internal sealed class AutoModFilter
{
    private const int MaxCustomRules = 256;
    private const int MaxRegexRules = 32;
    private List<(AutoModRule Rule, Regex? Regex)> _checks = [];

    public AutoModRule[] Rules { get; private set; } = [];
    public int HeadsetCount { get; private set; }

    public string? Build(AutoModSettings settings, IEnumerable<string> headsetWords)
    {
        var defaults = settings.Defaults;
        if (defaults is not { Pattern: "", Regex: false, Action: >= AutoModAction.Block } ||
            string.IsNullOrWhiteSpace(defaults.Reason))
            return "automod-default-error";
        if (settings.Custom.Length > MaxCustomRules)
            return "automod-rule-limit";

        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var custom in settings.Custom)
        {
            if (!custom.Regex && !words.Add(custom.Pattern))
                return "automod-duplicate";
        }

        var rules = new List<AutoModRule> { defaults };
        foreach (var word in headsetWords)
        {
            if (string.IsNullOrWhiteSpace(word) || !words.Add(word))
                continue;

            rules.Add(settings.HeadsetOverrides.FirstOrDefault(r => word.Equals(r.Pattern, StringComparison.OrdinalIgnoreCase))
                ?? new AutoModRule(word, false, AutoModAction.Default, 0, ""));
        }

        var headsetCount = rules.Count - 1;
        rules.AddRange(settings.Custom);
        var patterns = new HashSet<string>(StringComparer.Ordinal);
        var checks = new List<(AutoModRule Rule, Regex? Regex)>();
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (!Enum.IsDefined(rule.Action) || rule.Reason is not { Length: <= 512 } ||
                rule.Reason.Any(char.IsControl) || rule.Pattern is not { Length: <= 256 } ||
                rule.Pattern.Any(char.IsControl) || (i != 0 && string.IsNullOrWhiteSpace(rule.Pattern)))
                return "automod-invalid";

            if (rule.Action == AutoModAction.TemporaryBan ? rule.Minutes is 0 or > 5256000 : rule.Minutes != 0)
                return "automod-duration-error";

            if (i == 0)
                continue;

            Regex? regex = null;
            if (rule.Regex)
            {
                if (!patterns.Add(rule.Pattern))
                    return "automod-duplicate";
                if (patterns.Count > MaxRegexRules)
                    return "automod-regex-limit";
                try
                {
                    regex = new Regex(rule.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant |
                        RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));
                    if (regex.IsMatch(string.Empty))
                        return "automod-regex-error";
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
                {
                    return "automod-regex-error";
                }
            }

            if (rule.Action == AutoModAction.Disabled)
                continue;

            var action = rule.Action == AutoModAction.Default ? defaults : rule;
            checks.Add((rule with
            {
                Action = action.Action,
                Minutes = action.Minutes,
                Reason = string.IsNullOrWhiteSpace(rule.Reason) ? defaults.Reason : rule.Reason,
            }, regex));
        }

        HeadsetCount = headsetCount;
        Rules = rules.ToArray();
        _checks = checks.OrderByDescending(c => c.Rule.Action).ThenByDescending(c => c.Rule.Minutes)
            .ThenByDescending(c => c.Rule.Reason != defaults.Reason).ToList();
        return null;
    }

    public AutoModRule? Match(string message, string? original = null)
    {
        foreach (var (rule, regex) in _checks)
        {
            if (Matches(rule, regex, message) || original != null && Matches(rule, regex, original))
                return rule;
        }

        return null;
    }

    private static bool Matches(AutoModRule rule, Regex? regex, string message)
    {
        if (regex == null)
            return HeadsetPunishmentSystem.CountMatches(message, rule.Pattern) > 0;

        foreach (var match in regex.EnumerateMatches(message))
        {
            if (match.Length > 0)
                return true;
        }

        return false;
    }
}
