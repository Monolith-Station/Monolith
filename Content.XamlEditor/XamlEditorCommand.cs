#if DEBUG || TOOLS
using System.IO;
using System.Numerics;
using System.Reflection;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Client.UserInterface.XAML.Proxy;
using Robust.Shared.Console;
using Robust.Shared.IoC;

namespace Content.Client.Debugging.XamlEditor;

internal sealed class XamlEditorCommand : IConsoleCommand
{
    public string Command => "xamledit";
    public string Description => "Edit a local Content.Client XAML file with a live layout preview.";
    private const string OsWindowFlag = "--os-window";
    public string Help => $"xamledit <menu name or path relative to Content.Client> [{OsWindowFlag}] — e.g. xamledit GasMixerWindow {OsWindowFlag}";

    private readonly Dictionary<string, string> _menus = new(StringComparer.OrdinalIgnoreCase);
    private readonly CompletionOption[] _options;

    public XamlEditorCommand()
    {
        // Robust stores the dotted resource name, not a filesystem path. Index it once at command
        // registration without constructing controls or reading the source tree on each keystroke.
        const string prefix = "Content.Client.";
        var menus = new List<(Type Type, string Path)>();
        foreach (var type in Assembly.Load("Content.Client").GetTypes())
        {
            if (type.GetCustomAttribute<XamlMetadataAttribute>() is not { FileName: var file } ||
                !file.StartsWith(prefix, StringComparison.Ordinal) || !file.EndsWith(".xaml", StringComparison.Ordinal))
                continue;

            menus.Add((type, file[prefix.Length..^5].Replace('.', '/') + ".xaml"));
        }

        foreach (var group in menus.GroupBy(menu => menu.Type.Name, StringComparer.OrdinalIgnoreCase))
        {
            var unique = group.Count() == 1;
            foreach (var (type, path) in group)
                _menus.Add(unique ? type.Name : type.FullName!, path);
        }
        _options = _menus.Select(pair => new CompletionOption(pair.Key, pair.Value)).Order().ToArray();
    }

    public CompletionResult GetCompletion(IConsoleShell shell, string[] args) =>
        (shell.IsLocal, args.Length) switch
        {
            (true, 1) => new CompletionResult(_options, "Menu name or relative .xaml path"),
            (true, 2) => new CompletionResult([new CompletionOption(OsWindowFlag, "Open in a separate OS window")], null),
            _ => CompletionResult.Empty,
        };

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (!shell.IsLocal || args is not ([_] or [_, OsWindowFlag]))
        {
            shell.WriteError(Help);
            return;
        }

        XamlEditorPanel? panel = null;
        DefaultWindow? window = null;
        OSWindow? native = null;
        try
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var root = Path.Combine(dir.FullName, "Content.Client");
                if (!File.Exists(Path.Combine(root, "Content.Client.csproj")))
                    continue;

                var path = _menus.GetValueOrDefault(args[0], args[0]);
                panel = new XamlEditorPanel(new XamlDocument(root, path));
                var screen = IoCManager.Resolve<IUserInterfaceManager>().RootControl.Size;
                var size = Vector2.Min(screen * 0.9f, new Vector2(1440, 960));
                var title = $"XAML editor — {path}";
                if (args.Length == 2)
                {
                    native = new OSWindow { Title = title, SetSize = size };
                    native.AddChild(panel);
                    native.Show();
                    return;
                }

                window = new DefaultWindow { Title = title, SetSize = size };
                window.Contents.AddChild(panel);
                window.OpenCentered();
                return;
            }
            shell.WriteError("Run the client from a source checkout to edit XAML.");
        }
        catch (Exception e)
        {
            // Opening can fail before the panel has entered the tree and can handle its own exit.
            panel?.ReleasePreview();
            window?.Close();
            native?.Close();
            shell.WriteError(e.Message);
        }
    }
}
#endif
