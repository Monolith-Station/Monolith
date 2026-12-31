# In-game XAML editor

The normal client sandbox forbids direct access to source files, so Robust skips this optional module by default. To edit files, launch a Debug or Tools client from a **trusted local checkout** with the engine's development flag for that process only. For example, on Linux or macOS:

```sh
ROBUST_DISABLE_SANDBOX=1 dotnet run --project Content.Client -c Debug
```

This disables sandboxing for all modules in that client. Use it only for local development, not untrusted content. Release builds do not include the editor.

Type `xamledit ` in the local console to see compiled menu names with their source paths. Select a suggestion or enter a name (case-insensitive):

```
xamledit GasMixerWindow
```

The editor opens in-game by default. Append `--os-window` to open it in a separate desktop window, e.g. `xamledit GasMixerWindow --os-window`.

You can also use paths relative to `Content.Client`, e.g. `xamledit Atmos/UI/GasMixerWindow.xaml`, including files added since the last build. Select a node in the tree or click its preview. Use **Add child** on a container, **Up** / **Down** to reorder siblings, or **Delete subtree** to remove the selection. Select an existing attribute or search **Attributes…** for writable properties of the selected control. **Values…** lists enum and Boolean choices. You can still type names and values manually, including markup extensions. Press **Set attribute** to apply the edit.

**Show raw XAML** opens a read-only source pane beside the preview. It tracks unsaved edits and undo, without including preview-only changes.

To change parents, drag an element in the tree onto its new container. A cyan outline marks the drop target. Release outside a valid row to cancel. Alternatively, select an element, click **Move subtree**, select the destination container in the tree or preview, then click **Move here**. The subtree becomes its last child. Use **Up** to adjust its position, **Cancel move** to abandon a pending move, or **Undo** to reverse it.

**Hide in preview** hides the selected control and its children without changing the XAML or adding an undo step. Select a `[hidden]` node in the tree and click **Show in preview** to restore it. These choices follow controls through edits and undo, and expire when the editor closes. Controls hidden by the XAML itself stay hidden.

**Undo** steps back through unsaved edits. Closing discards them. **Save to file** replaces the source and clears undo history. Existing tags keep their attribute spacing, quotes and namespace prefixes. If the XAML did not compile, review the error and fix it or explicitly choose **Save anyway**. Editing or undoing cancels that confirmation. If the file changed on disk, reopen it instead. Reopen the affected game UI to pick up engine hot reload where available.

The editor compiles an in-memory copy with Robust’s XAML hot-reload compiler. It uses real controls, style boxes, markup extensions and property setters without installing unsaved edits in the game’s hot-reload registry. **Custom control constructors and lifecycle hooks run in the client.** Only preview trusted source.

The preview shows the layout, not a running game screen. It does not run the edited file’s code-behind or supply server data. If a file declares its own class as the root, the preview uses a base control to avoid loading the saved layout twice. The editor tries layout before accepting an edit. If compilation or construction fails, or the document contains a known control that subscribes to game services in its constructor, the editor uses simpler controls or placeholders. Only compilation errors require save confirmation. Check the diff and rebuild after changing named controls, since C# may reference them.

`XamlPreview.Palette` controls the add menu, not which types the compiler can preview. To check byte-for-byte load/save round trips and compilation of all client XAML resources without constructing controls, run `dotnet test Content.Tests --filter FullyQualifiedName~CompileAllClientPreviews`.
