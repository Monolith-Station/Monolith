#if DEBUG || TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Content.Client.Debugging.XamlEditor;
using Moq;
using NUnit.Framework;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.XAML.Proxy;
using Robust.Shared.Console;
using Robust.Shared.ContentPack;
using Robust.Shared.Input;
using Robust.Shared.IoC;
using Robust.Shared.Maths;
using Robust.Shared.Utility;
using Robust.UnitTesting;

namespace Content.Tests.Client.UserInterface;

public sealed class XamlLayoutProbe : Control
{
    public bool FailLayout { get; set; }
    protected override Vector2 ArrangeOverride(Vector2 finalSize) =>
        FailLayout ? throw new InvalidOperationException("Test layout failure") : base.ArrangeOverride(finalSize);
}

[TestFixture]
public sealed class XamlEditorTest : RobustUnitTest
{
    public override UnitTestProject Project => UnitTestProject.Client;

    private const string Source = """
        <BoxContainer xmlns="https://spacestation14.io" xmlns:custom="urn:custom" Orientation="Vertical">
            <Label Text="First"/>
            <!-- keep -->
            <custom:Widget Name="Other"/>
        </BoxContainer>
        """;

    private string _root = default!;
    private string PathName => Path.Combine(_root, "Example.xaml");

    [OneTimeSetUp]
    public void Initialize()
    {
        IoCManager.Resolve<IUserInterfaceManager>().InitializeTesting();
        var proxy = typeof(XamlProxyManager).GetInterface("IXamlProxyManager")!;
        ((XamlProxyManager) IoCManager.ResolveType(proxy)).Initialize();
    }

    [SetUp]
    public void CreateFile()
    {
        _root = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(PathName, Source.ReplaceLineEndings("\r\n"), Encoding.UTF8);
    }

    [TearDown]
    public void Cleanup() => Directory.Delete(_root, true);

    [Test]
    public void EditorIsAnOptionalModule()
    {
        var editor = typeof(XamlEditorCommand).Assembly;
        Assert.That(editor.IsDefined(typeof(SkipIfSandboxedAttribute), false), Is.True);
        var client = typeof(Content.Client.UserInterface.Controls.FancyWindow).Assembly;
        Assert.That(client.GetReferencedAssemblies().Any(a => a.Name == editor.GetName().Name), Is.False);
    }

    [Test]
    public void CommandCompletesMenuNamesWithSourcePaths()
    {
        var command = new XamlEditorCommand();
        var shell = new Mock<IConsoleShell>();
        Assert.That(command.GetCompletion(shell.Object, [""]).Options, Is.Empty);
        shell.SetupGet(s => s.IsLocal).Returns(true);
        var options = command.GetCompletion(shell.Object, [""]).Options;
        Assert.That(options.Single(o => o.Value == "GasMixerWindow").Hint, Is.EqualTo("Atmos/UI/GasMixerWindow.xaml"));
        Assert.That(command.GetCompletion(shell.Object, ["GasMixerWindow", ""]).Options.Single().Value, Is.EqualTo("--os-window"));
        Assert.That(command.GetCompletion(shell.Object, ["GasMixerWindow", "--os-window", ""]).Options, Is.Empty);
        command.Execute(shell.Object, "", ["GasMixerWindow", "--invalid"]);
        shell.Verify(s => s.WriteError(command.Help), Times.Once);
    }

    [Test]
    public void EditAndSave()
    {
        var source = new XamlDocument(_root, "Example.xaml");
        var root = source.Document.Root!;
        var button = XamlDocument.AddChild(root, "Button");
        button.SetAttributeValue("Text", "A & B");
        XamlDocument.Move(button, true);
        XamlDocument.Delete(root.Elements().First());
        Assert.That(File.ReadAllText(PathName), Is.EqualTo(Source.ReplaceLineEndings("\r\n")));
        source.Save();

        var saved = XDocument.Load(PathName).Root!;
        Assert.That(saved.Elements().First().Name, Is.EqualTo(root.Name.Namespace + "Button"));
        Assert.That(saved.Elements().First().Attribute("Text")!.Value, Is.EqualTo("A & B"));
        Assert.That(saved.Elements().Last().Name, Is.EqualTo(XName.Get("Widget", "urn:custom")));
        Assert.That(saved.Nodes().OfType<XComment>().Single().Value, Is.EqualTo(" keep "));
        Assert.That(File.ReadAllBytes(PathName).AsSpan().StartsWith(Encoding.UTF8.Preamble), Is.True);
        Assert.That(File.ReadAllText(PathName), Does.Contain("\r\n"));
    }

    [Test]
    public void KeepsStartTagsAndPrefixesThroughEdits()
    {
        var original = """
            <ui:BoxContainer xmlns:ui="https://spacestation14.io"
                             xmlns:alias="https://spacestation14.io">
                <!-- <ignored> -->
                <ui:Label
                    Text = 'Old > text'
                    Name="Caption"/>
                <alias:Label Text="A &#38; B" />
            </ui:BoxContainer>
            """.ReplaceLineEndings("\r\n");
        File.WriteAllText(PathName, original, Encoding.UTF8);
        var source = new XamlDocument(_root, "Example.xaml");
        Assert.That(source.GetSourceText(), Is.EqualTo(original));
        source.Document = source.CopyForEdit();
        var label = source.Document.Root!.Elements().First();
        label.SetAttributeValue("Text", "It's A & B");
        source.Save();
        Assert.That(File.ReadAllText(PathName), Is.EqualTo(original.Replace("Old > text", "It&apos;s A &amp; B")));
        label.SetAttributeValue("Name", null);
        label.SetAttributeValue("Visible", false);
        XamlDocument.Move(label, false);
        source.Save();
        var saved = XDocument.Load(PathName).Root!.Elements().Last();
        Assert.That(saved.Attribute("Text")!.Value, Is.EqualTo("It's A & B"));
        Assert.That(saved.Attribute("Visible")!.Value, Is.EqualTo("false"));
        Assert.That(saved.Attribute("Name"), Is.Null);
    }

    [Test]
    public void AcceptsCustomControlWithoutDefaultNamespace()
    {
        File.WriteAllText(PathName, """<ui:RadialMenu xmlns:ui="clr-namespace:Content.Client.UserInterface.Controls"/>""");
        var source = new XamlDocument(_root, "Example.xaml");
        XamlDocument.AddChild(source.Document.Root!, "Label");
        var saved = XElement.Parse(source.GetSourceText());
        Assert.That(saved.Elements().Single().Name, Is.EqualTo(XName.Get("Label", "https://spacestation14.io")));
        File.WriteAllText(PathName, """<NotAControl xmlns="https://spacestation14.io"/>""");
        Assert.Throws<InvalidDataException>(() => new XamlDocument(_root, "Example.xaml"));
    }

    [Test]
    public void ProtectSource()
    {
        Assert.Throws<ArgumentException>(() => new XamlDocument(_root, "../Example.xaml"));
        Assert.Throws<ArgumentException>(() => new XamlDocument(_root, PathName));
        Assert.Throws<ArgumentException>(() => new XamlDocument(_root, "other.cs"));
        var source = new XamlDocument(_root, "Example.xaml");
        Assert.Throws<InvalidOperationException>(() => XamlDocument.Delete(source.Document.Root!));
        File.WriteAllText(PathName, "external edit");
        Assert.Throws<IOException>(source.Save);
        Assert.That(File.ReadAllText(PathName), Is.EqualTo("external edit"));
    }

    [TestCase("Orientation", "99")]
    [TestCase("Align", "99")]
    [TestCase("MaxWidth", "-1")]
    [TestCase("MinSize", "NaN 100")]
    [TestCase("Margin", "1 2 3")]
    public void RejectInvalidLayout(string key, string value)
    {
        var root = XElement.Parse(Source);
        root.SetAttributeValue(key, value);
        Assert.Throws<FormatException>(() => new XamlPreview(root, _ => { }));
        root.Elements().Last().Remove();
        Assert.Throws<FormatException>(() => new XamlPreview(root, _ => { }));
    }

    [Test]
    public void RejectsConflictingSizeConstraintsEvenWhenHidden()
    {
        var root = XElement.Parse("""
            <BoxContainer xmlns="https://spacestation14.io">
                <Label Visible="False" MinSize="200 50" MaxWidth="100"/>
            </BoxContainer>
            """);
        Assert.Throws<FormatException>(() => new XamlPreview(root, _ => { }));
    }

    [Test, Explicit("Round-trip and JIT-compile the complete client XAML corpus without running game constructors.")]
    public void CompileAllClientPreviews()
    {
        var errors = new List<string>();
        var count = 0;
        foreach (var type in typeof(Content.Client.Entry.EntryPoint).Assembly.GetTypes())
        {
            if (type.GetCustomAttribute<XamlMetadataAttribute>() is not { } metadata)
                continue;
            count++;
            try
            {
                File.WriteAllText(PathName, metadata.Content);
                var original = File.ReadAllBytes(PathName);
                var source = new XamlDocument(_root, "Example.xaml");
                source.Document = source.CopyForEdit();
                source.Save();
                if (!File.ReadAllBytes(PathName).SequenceEqual(original))
                    throw new InvalidDataException("Unedited source changed on save.");
                XamlPreviewCompiler.CompilePreview(source.Document.Root!, metadata.FileName, []);
            }
            catch (Exception e)
            {
                errors.Add($"{metadata.FileName}: {e.Message}");
            }
        }
        TestContext.Progress.WriteLine($"Compiled {count - errors.Count} of {count} client previews.");
        Assert.That(count, Is.Positive);
        Assert.That(errors, Is.Empty, string.Join('\n', errors));
    }

    [Test]
    public void CompileCustomControlsAndProperties()
    {
        var root = XElement.Parse("""
            <ui:FancyWindow xmlns="https://spacestation14.io" xmlns:ui="clr-namespace:Content.Client.UserInterface.Controls"
                            xmlns:g="clr-namespace:Robust.Client.Graphics;assembly=Robust.Client" Title="Preview">
                <ui:StripeBack HasMargins="False">
                    <PanelContainer>
                        <PanelContainer.PanelOverride>
                            <g:StyleBoxFlat BackgroundColor="#123456"/>
                        </PanelContainer.PanelOverride>
                        <Label Name="Caption" Text="Unsaved" ClipText="True"/>
                    </PanelContainer>
                </ui:StripeBack>
            </ui:FancyWindow>
            """);
        var original = new XElement(root);
        var preview = new XamlPreview(root, _ => { });
        Assert.That(preview.PreviewError, Is.Null);
        var window = (Content.Client.UserInterface.Controls.FancyWindow) preview.GetChild(0);
        Assert.That(window.Title, Is.EqualTo("Preview"));
        var stripe = (Content.Client.UserInterface.Controls.StripeBack) window.XamlChildren.Single();
        Assert.That(stripe.HasMargins, Is.False);
        Assert.That(stripe.Name, Is.Null);
        var panel = (PanelContainer) stripe.GetChild(0);
        Assert.That(((StyleBoxFlat) panel.PanelOverride!).BackgroundColor, Is.EqualTo(Color.FromHex("#123456")));
        preview.Selected = root.Elements().Single();
        Assert.That(preview.SelectedControl, Is.SameAs(stripe));
        preview.Selected = root.Descendants().Last();
        var caption = window.FindControl<Label>("Caption");
        Assert.That(preview.SelectedControl, Is.SameAs(caption));
        Assert.That(caption.ClipText, Is.True);
        Assert.That(XNode.DeepEquals(original, root), Is.True);
    }

    [Test]
    public void SelfRootDoesNotLoadSavedChildren()
    {
        var root = XElement.Parse("""
            <ui:ChangelogTab xmlns="https://spacestation14.io" xmlns:ui="clr-namespace:Content.Client.Changelog">
                <Label Text="Unsaved"/>
            </ui:ChangelogTab>
            """);
        var preview = new XamlPreview(root, _ => { }, "Content.Client.Changelog.ChangelogTab.xaml");
        Assert.That(preview.PreviewError, Is.Null);
        var contents = preview.GetChild(0);
        Assert.That(contents, Is.TypeOf<Control>());
        Assert.That(((Label) contents.Children.Single()).Text, Is.EqualTo("Unsaved"));
    }

    [Test]
    public void SelfRootedWindowKeepsWindowPropertiesWithoutExtraChrome()
    {
        var root = XElement.Parse("""
            <ui:PaperWindow xmlns="https://spacestation14.io" xmlns:ui="clr-namespace:Content.Client.Paper.UI" Resizable="False">
                <Label Text="Unsaved"/>
            </ui:PaperWindow>
            """);
        var preview = new XamlPreview(root, _ => { }, "Content.Client.Paper.UI.PaperWindow.xaml");
        Assert.That(preview.PreviewError, Is.Null);
        var window = (XamlPreviewWindow) preview.GetChild(0);
        Assert.That(window.Resizable, Is.False);
        Assert.That(((Label) window.Children.Single()).Text, Is.EqualTo("Unsaved"));
    }

    private static IEnumerable<Control> Descendants(Control root) =>
        root.Children.SelectMany(child => Descendants(child).Prepend(child));

    private static void Click(Control root, string caption)
    {
        var button = Descendants(root).OfType<Button>().Single(b => b.Text == caption);
        Assert.That(button.Disabled, Is.False);
        button.Mode = BaseButton.ActionMode.Press;
        button.MuteSounds = true;
        var click = new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, BoundKeyState.Down, default, false, default, default);
        typeof(BaseButton).GetMethod("KeyBindDown", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(button, [click]);
    }

    private static void SetAttribute(XamlEditorPanel panel, string key, string value)
    {
        var editor = Descendants(panel).OfType<XamlAttributeEditor>().Single();
        var inputs = Descendants(editor).OfType<LineEdit>().ToArray();
        inputs.Single(input => input.PlaceHolder == "Attribute").Text = key;
        inputs.Single(input => input.PlaceHolder == "Value").Text = value;
        Click(panel, "Set attribute");
    }

    [Test]
    public void RejectedLayoutKeepsPreviousPreviewAndReleasesReplacedTrees()
    {
        File.WriteAllText(PathName, """
            <test:XamlLayoutProbe xmlns:test="clr-namespace:Content.Tests.Client.UserInterface;assembly=Content.Tests"/>
            """);
        var source = new XamlDocument(_root, "Example.xaml");
        var panel = new XamlEditorPanel(source);
        IoCManager.Resolve<IUserInterfaceManager>().WindowRoot.AddChild(panel);
        var original = Descendants(panel).OfType<XamlLayoutProbe>().Single();
        try
        {
            SetAttribute(panel, "FailLayout", "True");
            Assert.That(source.Document.Root!.Attribute("FailLayout"), Is.Null);
            Assert.That(Descendants(panel).OfType<XamlLayoutProbe>().Single(), Is.SameAs(original));
            Assert.That(original.Disposed, Is.False);
            SetAttribute(panel, "MinWidth", "30");
            Assert.That(original.Disposed, Is.True);
            var replacement = Descendants(panel).OfType<XamlLayoutProbe>().Single();
            Click(panel, "Undo");
            Assert.That(replacement.Disposed, Is.True);
            var last = Descendants(panel).OfType<XamlLayoutProbe>().Single();
            panel.Orphan();
            Assert.That(last.Disposed, Is.True);
        }
        finally
        {
            panel.Orphan();
        }
    }

    [Test]
    public void CompilationFailureRequiresExplicitSaveForCurrentEdit()
    {
        const string original = """<BoxContainer xmlns="https://spacestation14.io"/>""";
        File.WriteAllText(PathName, original);
        var source = new XamlDocument(_root, "Example.xaml");
        var panel = new XamlEditorPanel(source);
        var confirm = Descendants(panel).OfType<Button>().Single(b => b.Text == "Save anyway");
        SetAttribute(panel, "UnknownProperty", "typo");
        Click(panel, "Save to file");
        Assert.That(confirm.Visible, Is.True);
        Assert.That(File.ReadAllText(PathName), Is.EqualTo(original));
        Click(panel, "Undo");
        Assert.That(confirm.Visible, Is.False);
        Assert.That(source.GetSourceText(), Is.EqualTo(original));
        SetAttribute(panel, "UnknownProperty", "intentional");
        Click(panel, "Save to file");
        Click(panel, "Save anyway");
        Assert.That(File.ReadAllText(PathName), Does.Contain("UnknownProperty=\"intentional\""));
        Assert.That(confirm.Visible, Is.False);
    }

    [Test]
    public void ServiceSubscribersUsePlaceholdersWithoutBlockingSave()
    {
        File.WriteAllText(PathName, """
            <BoxContainer xmlns="https://spacestation14.io" xmlns:tabs="clr-namespace:Content.Client.Administration.UI.Tabs">
                <tabs:ServerTab/>
            </BoxContainer>
            """);
        var panel = new XamlEditorPanel(new XamlDocument(_root, "Example.xaml"));
        var preview = Descendants(panel).OfType<XamlPreview>().Single();
        Assert.That(preview.CompilationFailed, Is.False);
        Assert.That(preview.PreviewError, Does.Contain("game services"));
        Assert.That(Descendants(preview).OfType<Content.Client.Administration.UI.Tabs.ServerTab>(), Is.Empty);
        Click(panel, "Add child");
        Click(panel, "Save to file");
        Assert.That(File.ReadAllText(PathName), Does.Contain("Text=\"Label\""));
    }

    [Test]
    public void AttributeAndValuePickersFollowSelection()
    {
        File.WriteAllText(PathName, """
            <BoxContainer xmlns="https://spacestation14.io" xmlns:ui="clr-namespace:Content.Client.UserInterface.Controls" Orientation="Vertical">
                <ui:StripeBack HasMargins="False"/>
            </BoxContainer>
            """);
        var source = new XamlDocument(_root, "Example.xaml");
        var panel = new XamlEditorPanel(source);
        var editor = Descendants(panel).OfType<XamlAttributeEditor>().Single();
        var keys = Descendants(editor).OfType<OptionButton>().Single(b => b.Filterable);
        var values = Descendants(editor).OfType<OptionButton>().Single(b => !b.Filterable);
        string[] Choices(OptionButton picker) => Enumerable.Range(1, picker.ItemCount - 1)
            .Select(i => (string) picker.GetItemMetadata(i)!).ToArray();

        Assert.That(Choices(keys), Does.Contain("HorizontalAlignment").And.Contain("Orientation").And.Not.Contain("Parent"));
        Click(keys.OptionsScroll, "Orientation");
        Assert.That(editor.Value, Is.EqualTo("Vertical"));
        Assert.That(Choices(values), Is.EquivalentTo(new[] { "Horizontal", "Vertical" }));
        Click(values.OptionsScroll, "Horizontal");
        Click(panel, "Set attribute");
        Assert.That(source.Document.Root!.Attribute("Orientation")!.Value, Is.EqualTo("Horizontal"));

        var tree = Descendants(panel).OfType<ItemList>().First();
        tree[1].Selected = true;
        Assert.That(Choices(keys), Does.Contain("HasMargins").And.Not.Contain("Orientation"));
        Assert.That(values.Visible, Is.False);
        Descendants(editor).OfType<ItemList>().Single()[0].Selected = true;
        Assert.That(editor.Value, Is.EqualTo("False"));
        Assert.That(Choices(values), Is.EquivalentTo(new[] { "True", "False" }));
        Click(keys.OptionsScroll, "Access");
        Assert.That(Choices(values), Does.Contain("Public"));
        Click(keys.OptionsScroll, "Name");
        Assert.That(values.Visible, Is.False);
        Descendants(editor).OfType<LineEdit>().First().SetText("HorizontalAlignment", true);
        Assert.That(Choices(values), Does.Contain("Center"));

        editor.Inspect(XElement.Parse("""<StyleBoxFlat xmlns="clr-namespace:Robust.Client.Graphics;assembly=Robust.Client"/>"""), null);
        Assert.That(Choices(keys), Does.Contain("BackgroundColor").And.Not.Contain("Visible"));
        editor.Inspect(XElement.Parse("""<Widget xmlns="urn:custom"/>"""), null);
        Assert.That(keys.Visible, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MoveSubtreeToAnotherParentAndUndo(bool drag)
    {
        File.WriteAllText(PathName, """
            <BoxContainer xmlns="https://spacestation14.io">
                <BoxContainer>
                    <PanelContainer Name="Moving">
                        <Label Text="Keep"/>
                    </PanelContainer>
                </BoxContainer>
                <BoxContainer Name="Target"/>
            </BoxContainer>
            """);
        var source = new XamlDocument(_root, "Example.xaml");
        var original = source.GetSourceText();
        var panel = new XamlEditorPanel(source);
        var tree = Descendants(panel).OfType<ItemList>().First();
        tree[2].Selected = true;
        if (drag)
        {
            tree.Arrange(new UIBox2(0, 0, 300, 200));
            tree[2].Region = new UIBox2(0, 40, 300, 60);
            tree[4].Region = new UIBox2(0, 80, 300, 100);
            var down = new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, BoundKeyState.Down, default, true, default, new(10, 50));
            var up = new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, BoundKeyState.Up, default, true, default, new(10, 90));
            tree.GetType().GetMethod("KeyBindDown", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(tree, [down]);
            tree.GetType().GetMethod("KeyBindUp", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(tree, [up]);
        }
        else
        {
            Click(panel, "Move subtree");
            tree[3].Selected = true;
            Assert.That(Descendants(panel).OfType<Button>().Single(b => b.Text == "Move here").Disabled, Is.True);
            tree[4].Selected = true;
            Click(panel, "Move here");
        }
        var moved = source.Document.Root!.Elements().Last().Elements().Single();
        Assert.That(moved.Attribute("Name")!.Value, Is.EqualTo("Moving"));
        Assert.That(moved.Elements().Single().Attribute("Text")!.Value, Is.EqualTo("Keep"));
        Assert.That(Descendants(panel).OfType<XamlPreview>().Single().Selected, Is.SameAs(moved));
        Click(panel, "Undo");
        Assert.That(source.GetSourceText(), Is.EqualTo(original));
    }

    [Test]
    public void HidingIsPreviewOnlyAndFollowsMovedNodesThroughUndo()
    {
        File.WriteAllText(PathName, """
            <BoxContainer xmlns="https://spacestation14.io">
                <Label Text="First"/><Label Text="Second"/><Label Visible="False"/>
            </BoxContainer>
            """);
        var source = new XamlDocument(_root, "Example.xaml");
        var original = new XDocument(source.Document);
        var panel = new XamlEditorPanel(source);
        var tree = Descendants(panel).OfType<ItemList>().First();
        Control Selected() => Descendants(panel).OfType<XamlPreview>().Single().SelectedControl!;
        tree[1].Selected = true;
        Click(panel, "Hide in preview");
        Assert.That(Selected().Visible, Is.False);
        Assert.That(tree[1].Text, Does.Contain("[hidden]"));
        Assert.That(XNode.DeepEquals(original, source.Document), Is.True);
        Click(panel, "Down");
        Assert.That(tree[2].Text, Does.Contain("[hidden]").And.Contain("First"));
        Assert.That(Selected().Visible, Is.False);
        Click(panel, "Undo");
        Assert.That(tree[1].Text, Does.Contain("[hidden]"));
        Assert.That(Selected().Visible, Is.False);
        Click(panel, "Show in preview");
        Assert.That(Selected().Visible, Is.True);
        tree[3].Selected = true;
        Click(panel, "Hide in preview");
        Click(panel, "Show in preview");
        Assert.That(Selected().Visible, Is.False);
        tree[1].Selected = true;
        Assert.That(Selected().Visible, Is.True);
        Assert.That(XNode.DeepEquals(original, source.Document), Is.True);
    }

    [Test]
    public void RawXamlFollowsEditsAndUndo()
    {
        var source = new XamlDocument(_root, "Example.xaml");
        var panel = new XamlEditorPanel(source);
        var raw = Descendants(panel).OfType<TextEdit>().Single();
        Assert.That(raw.Visible, Is.False);
        Click(panel, "Show raw XAML");
        Assert.That(raw.Visible, Is.True);
        Assert.That(raw.Editable, Is.False);
        var original = Rope.Collapse(raw.TextRope);
        Assert.That(original, Does.Contain("<!-- keep -->").And.Contain("custom:Widget"));
        Click(panel, "Add child");
        Assert.That(Rope.Collapse(raw.TextRope), Does.Contain("Text=\"Label\""));
        Click(panel, "Undo");
        Assert.That(Rope.Collapse(raw.TextRope), Is.EqualTo(original));
        Click(panel, "Hide raw XAML");
        Assert.That(raw.Visible, Is.False);
    }

    [Test]
    public void BuildPreviewAndEditor()
    {
        var source = new XamlDocument(_root, "Example.xaml");
        var preview = new XamlPreview(source.Document.Root!, _ => { });
        Assert.That(preview.PreviewError, Is.Not.Null);
        var box = (BoxContainer) preview.GetChild(0);
        Assert.That(box.Orientation, Is.EqualTo(BoxContainer.LayoutOrientation.Vertical));
        Assert.That(((Label) box.GetChild(0)).Text, Is.EqualTo("First"));
        var panel = new XamlEditorPanel(source);
        panel.Arrange(new UIBox2(0, 0, 960, 620));
        var viewport = panel.GetChild(0).Children.OfType<ScrollContainer>().Single();
        Assert.That(viewport.Width, Is.GreaterThan(300));
        Assert.That(viewport.Children.OfType<XamlPreview>().Single().Selected, Is.SameAs(source.Document.Root));
    }
}
#endif
