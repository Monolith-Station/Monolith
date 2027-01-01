using System.IO;
using System.Text.Json;
using Content.Server._Mono.Administration;
using Content.Shared._Mono.Administration;
using NUnit.Framework;

namespace Content.Tests.Server._Mono.Administration;

[TestFixture]
public sealed class AutoModFilterTest
{
    private static AutoModRule Defaults => new("", false, AutoModAction.PermanentBan, 0, "default reason");

    [Test]
    public void InheritsWholeWordsWithoutCopyingThemToSettings()
    {
        var filter = new AutoModFilter();
        var settings = new AutoModSettings(Defaults, [], []);
        Assert.That(filter.Build(settings, ["test123", "TEST123"]), Is.Null);
        Assert.That(filter.HeadsetCount, Is.EqualTo(1));
        Assert.That(JsonSerializer.Serialize(settings), Does.Not.Contain("test123"));
        Assert.That(filter.Match("atest123 test1234"), Is.Null);
        var match = filter.Match("(TEST123)!");
        Assert.That(match?.Action, Is.EqualTo(AutoModAction.PermanentBan));
        Assert.That(match?.Reason, Is.EqualTo(Defaults.Reason));
    }

    [Test]
    public void HeadsetExceptionsSurviveReloadAndRespectActiveLists()
    {
        var filter = new AutoModFilter();
        var settings = new AutoModSettings(Defaults with { Action = AutoModAction.Block },
            [new("test123", false, AutoModAction.Disabled, 0, ""), new("test456", false, AutoModAction.Kick, 0, "override")], []);
        var saved = JsonSerializer.Deserialize<AutoModSettings>(JsonSerializer.Serialize(settings))!;
        Assert.That(filter.Build(saved, ["test123", "test456", "test789"]), Is.Null);
        Assert.That(filter.Match("test123"), Is.Null);
        Assert.That(filter.Match("test789")?.Action, Is.EqualTo(AutoModAction.Block));
        Assert.That(filter.Match("test789 test456")?.Reason, Is.EqualTo("override"));
        Assert.That(filter.Build(saved, []), Is.Null);
        Assert.That(filter.Match("test456"), Is.Null);
    }

    [Test]
    public void HighestPunishmentWinsWithItsOwnReason()
    {
        var filter = new AutoModFilter();
        var settings = new AutoModSettings(Defaults, [],
        [
            new("test1", false, AutoModAction.Kick, 0, "kick"),
            new("test2", false, AutoModAction.TemporaryBan, 30, "short"),
            new(@"test3\d+", true, AutoModAction.TemporaryBan, 60, "long"),
        ]);
        Assert.That(filter.Build(settings, ["test4"]), Is.Null);
        var match = filter.Match("test1 test2 TEST300");
        Assert.That(match?.Minutes, Is.EqualTo(60));
        Assert.That(match?.Reason, Is.EqualTo("long"));
        Assert.That(filter.Match("TEST300 test2 test1")?.Reason, Is.EqualTo("long"));
        Assert.That(filter.Match("test1 test2 TEST300 test4")?.Reason, Is.EqualTo(Defaults.Reason));
    }

    [Test]
    public void ActivatingAHeadsetListKeepsExistingCustomRules()
    {
        var filter = new AutoModFilter();
        var settings = new AutoModSettings(Defaults, [], [new("test1", false, AutoModAction.Block, 0, "custom")]);
        Assert.That(filter.Build(settings, ["TEST1", "test2"]), Is.Null);
        Assert.That(filter.HeadsetCount, Is.EqualTo(1));
        Assert.That(filter.Match("test1")?.Action, Is.EqualTo(AutoModAction.Block));
        Assert.That(filter.Match("test2")?.Action, Is.EqualTo(AutoModAction.PermanentBan));
    }

    [Test]
    public void InheritDurationAndOverrideOnlyReason()
    {
        var filter = new AutoModFilter();
        var settings = new AutoModSettings(Defaults with { Action = AutoModAction.TemporaryBan, Minutes = 90 },
            [], [new("test1", false, AutoModAction.Default, 0, "custom")]);
        Assert.That(filter.Build(settings, ["test2"]), Is.Null);
        var match = filter.Match("test2 test1");
        Assert.That(match?.Action, Is.EqualTo(AutoModAction.TemporaryBan));
        Assert.That(match?.Minutes, Is.EqualTo(90));
        Assert.That(match?.Reason, Is.EqualTo("custom"));
    }

    [Test]
    public void ZeroWidthMatchesNeverPunish()
    {
        var filter = new AutoModFilter();
        var settings = new AutoModSettings(Defaults, [],
        [
            new(@"\b", true, AutoModAction.PermanentBan, 0, ""),
            new(@"test1|\b", true, AutoModAction.Kick, 0, ""),
        ]);
        Assert.That(filter.Build(settings, []), Is.Null);
        Assert.That(filter.Match("ordinary words"), Is.Null);
        Assert.That(filter.Match("ordinary words test1")?.Action, Is.EqualTo(AutoModAction.Kick));
    }

    [Test]
    public void OriginalAndCleanedSpeechShareOnePriorityOrder()
    {
        var filter = new AutoModFilter();
        var settings = new AutoModSettings(Defaults, [], [new("test1", false, AutoModAction.Block, 0, "custom")]);
        Assert.That(filter.Build(settings, ["test2"]), Is.Null);
        Assert.That(filter.Match("test1", "test2")?.Action, Is.EqualTo(AutoModAction.PermanentBan));
        Assert.That(filter.Match("test2", "test1")?.Action, Is.EqualTo(AutoModAction.PermanentBan));
    }

    [Test]
    public void SavedRulesKeepThePreviousValidVersion()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "automod.json");
            var first = new AutoModSettings(Defaults with { Action = AutoModAction.Block }, [], []);
            var second = new AutoModSettings(Defaults with { Action = AutoModAction.Kick }, [], []);
            AutoModStore.Save(path, first);
            AutoModStore.Save(path, second);
            Assert.That(AutoModStore.Load(path, [], out _).Defaults, Is.EqualTo(second.Defaults));
            File.WriteAllText(path, "{");
            Assert.Throws<JsonException>(() => AutoModStore.Load(path, [], out _));
            Assert.That(AutoModStore.Load(path + ".bak", [], out _).Defaults, Is.EqualTo(first.Defaults));
            Assert.That(File.ReadAllText(path), Is.EqualTo("{"));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [TestCase("[")]
    [TestCase("a*")]
    [TestCase(@"(a)\1")]
    public void InvalidRegexRejected(string pattern)
    {
        var settings = new AutoModSettings(Defaults, [], [new(pattern, true, AutoModAction.Default, 0, "")]);
        Assert.That(new AutoModFilter().Build(settings, []), Is.EqualTo("automod-regex-error"));
    }

    [Test]
    public void ZeroMinutesCantTurnATemporaryBanIntoAPermanentBan()
    {
        var settings = new AutoModSettings(Defaults, [], [new("test1", false, AutoModAction.TemporaryBan, 0, "")]);
        Assert.That(new AutoModFilter().Build(settings, []), Is.EqualTo("automod-duration-error"));
    }
}
