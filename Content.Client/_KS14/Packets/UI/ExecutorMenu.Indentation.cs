using System.Text;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;

namespace Content.Client._KS14.Packets.UI;

public sealed partial class ExecutorMenu
{
    private const string Indent = "    ";

    private void OnEditorKey(GUIBoundKeyEventArgs args)
    {
        if (args.Handled || !_editor.Editable)
            return;

        var key = args.Function;
        var outdent = key == EngineKeyFunctions.GuiTabNavigatePrev;
        var enter = key == EngineKeyFunctions.TextNewline;
        var backspace = key == EngineKeyFunctions.TextBackspace;
        if (!outdent && !enter && !backspace && key != EngineKeyFunctions.TextTabComplete &&
            key != EngineKeyFunctions.GuiTabNavigateNext)
            return;

        SyncSource();
        var lower = _editor.SelectionLower.Index;
        var upper = _editor.SelectionUpper.Index;
        var lineStart = _source.AsSpan(0, lower).LastIndexOf('\n') + 1;
        var prefix = _source.AsSpan(lineStart, lower - lineStart);
        if (enter)
        {
            var indentation = 0;
            while (indentation < prefix.Length && prefix[indentation] is ' ' or '\t')
                indentation++;

            var before = prefix.TrimEnd();
            var open = before.IsEmpty ? '\0' : before[^1];
            var close = upper < _source.Length ? _source[upper] : '\0';
            var nested = open is '{' or '[' or '(';
            if (!nested && indentation == 0)
                return; // Let TextEdit handle ordinary newlines.

            var newline = "\n" + prefix[..indentation].ToString();
            var paired = (open, close) is ('{', '}') or ('[', ']') or ('(', ')');
            var insertion = nested ? newline + Indent : newline;
            Highlight.MeasureNewline(_source[..lower] + insertion);
            _editor.InsertAtCursor(paired ? insertion + newline : insertion);
            if (paired)
                _editor.CursorPosition = CursorAt(lower + insertion.Length);
        }
        else if (backspace)
        {
            if (lower != upper || prefix.IsEmpty || prefix.IndexOfAnyExcept(' ') >= 0)
                return;

            _editor.SelectionStart = CursorAt(lower - (prefix.Length - 1) % Indent.Length - 1);
            _editor.InsertAtCursor(string.Empty);
        }
        else if (!outdent && lower == upper)
            _editor.InsertAtCursor(Indent[(prefix.Length % Indent.Length)..]);
        else
            ShiftLines(lineStart, lower, upper, outdent);

        args.Handle();
    }

    private void ShiftLines(int start, int lower, int upper, bool outdent)
    {
        var backwards = _editor.CursorPosition.Index == lower;
        var result = new StringBuilder();
        var newLower = lower;
        var newUpper = upper;
        var line = start;
        do
        {
            var end = _source.IndexOf('\n', line);
            end = end < 0 ? _source.Length : end + 1;

            var removed = 0;
            if (outdent)
            {
                if (line < _source.Length && _source[line] == '\t')
                    removed = 1;
                else
                {
                    while (removed < Indent.Length && line + removed < _source.Length && _source[line + removed] == ' ')
                        removed++;
                }
            }
            else
                result.Append(Indent);

            result.Append(_source, line + removed, end - line - removed);
            if (line == start)
                newLower += outdent ? -Math.Min(removed, lower - line) : Indent.Length;
            newUpper += outdent ? -Math.Min(removed, upper - line) : Indent.Length;
            line = end;
        } while (line < upper); // An endpoint at the next line's start excludes that line.

        if (outdent && result.Length == line - start)
            return;

        _editor.CursorPosition = CursorAt(start);
        _editor.SelectionStart = CursorAt(line);
        _editor.InsertAtCursor(result.ToString());
        _editor.CursorPosition = CursorAt(backwards ? newLower : newUpper);
        _editor.SelectionStart = CursorAt(backwards ? newUpper : newLower);
    }

    private static TextEdit.CursorPos CursorAt(int index) => new(index, TextEdit.LineBreakBias.Top);
}
