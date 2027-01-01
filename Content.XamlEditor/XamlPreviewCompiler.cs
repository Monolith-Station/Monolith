#if DEBUG || TOOLS
using System.Reflection;
using System.Xml.Linq;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.CustomControls;
using Robust.Xaml;

namespace Content.Client.Debugging.XamlEditor;

// Self-rooted windows supply their own chrome. DefaultWindow would add a second title bar.
public sealed class XamlPreviewWindow : BaseWindow;

/// <summary>Compile a private populate method, never installing it in the game's hot-reload registry.</summary>
internal static class XamlPreviewCompiler
{
    // The JIT is internal to Robust.Xaml. Bind once: constructing it scans all loaded assemblies.
    private static readonly Lazy<Func<Type, Uri, string, string, XamlJitCompilerResult>> Compile = new(() =>
    {
        var type = typeof(XamlJitCompilerResult).Assembly.GetType("Robust.Xaml.XamlJitCompiler", true)!;
        return type.GetMethod("Compile")!.CreateDelegate<Func<Type, Uri, string, string, XamlJitCompilerResult>>(
            Activator.CreateInstance(type));
    });

    internal static MethodInfo CompilePreview(XElement source, string resourceName, List<(XElement Source, string Name)> nodes)
    {
        var root = new XElement(source);
        var client = Assembly.Load("Content.Client");
        var owner = client.GetType(resourceName[..^".xaml".Length]);
        // Some files declare their own code-behind class as the root. Constructing it would load the
        // saved XAML in its constructor, then populate it a second time with the unsaved document.
        if (owner != null && root.Name.LocalName == owner.Name && typeof(Control).IsAssignableFrom(owner))
        {
            var parent = owner.BaseType!;
            while (parent.IsAbstract || parent.GetConstructor(Type.EmptyTypes) == null)
                parent = parent == typeof(BaseWindow) ? typeof(XamlPreviewWindow) : parent.BaseType!;
            var ns = $"clr-namespace:{parent.Namespace};assembly={parent.Assembly.GetName().Name}";
            root.SetAttributeValue(XNamespace.Xmlns + "previewRoot", ns);
            root.Name = XName.Get(parent.Name, ns);
        }

        // Use the compiler's name scope, not child indices: windows and composite controls can insert
        // their own children or route XAML content into a different container. Never name style objects.
        var prefix = $"__preview_{Guid.NewGuid():N}_";
        foreach (var (original, copy) in source.Descendants().Zip(root.Descendants()))
        {
            if (copy.AncestorsAndSelf().Any(e => e.Name.LocalName.Contains('.')))
                continue;

            var name = (string?) copy.Attribute("Name") ?? prefix + nodes.Count;
            copy.SetAttributeValue("Name", name);
            nodes.Add((original, name));
        }

        var uri = new Uri($"resm:{resourceName}?assembly=Content.Client");
        var context = owner ?? client.GetType("Content.Client.Entry.EntryPoint", true)!;
        var result = Compile.Value(context, uri, resourceName, root.ToString(SaveOptions.DisableFormatting));
        if (result is XamlJitCompilerResult.Error error)
            throw error.Raw;

        return ((XamlJitCompilerResult.Success) result).MethodInfo;
    }

    // These controls subscribe to game services in their constructors. Some subscriptions
    // outlive even Dispose, so don't run those constructors at all. Still compile the markup
    // first so we can distinguish invalid edits from a preview-only limitation.
    private static bool RegistersWithGame(Type? type) => type?.FullName is
        "Content.Client.Administration.UI.Tabs.ServerTab" or
        "Content.Client.Administration.UI.Tabs.PlayerTab.PlayerTab" or
        "Content.Client.Administration.UI.CustomControls.PlayerListControl" or
        "Content.Client.Administration.UI.Bwoink.BwoinkControl" or
        "Content.Client.UserInterface.Systems.Chat.Widgets.ChatBox" or
        "Content.Client.Options.UI.Tabs.GraphicsTab";

    public static Control Build(XElement source, MethodInfo populate, List<(XElement Source, string Name)> nodes,
        Dictionary<XElement, Control> controls)
    {
        var rootType = populate.GetParameters()[1].ParameterType;
        if (RegistersWithGame(rootType) || source.Descendants().Any(n => RegistersWithGame(XamlDocument.ResolveDeclaredType(n.Name))))
            throw new InvalidOperationException("Using placeholders for controls that register with game services.");

        var control = (Control) Activator.CreateInstance(rootType)!;
        try
        {
            populate.Invoke(null, [null, control]);
            controls.Add(source, control);
            foreach (var (node, name) in nodes)
            {
                if (control.NameScope?.Find(name) is not { } child)
                    continue;
                if (node.Attribute("Name") == null)
                    child.Name = null;
                controls.Add(node, child);
            }
            return control;
        }
        catch
        {
            // Populate may already have constructed and attached part of the tree.
            XamlPreview.Release(control);
            throw;
        }
    }
}
#endif
