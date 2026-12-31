using System.Numerics;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Client._KS14.Packets.UI;

/// <summary>
/// TextEdit is sealed and has a single glyph colour. Overlay the source using the same
/// font, wrapping width and pixel scroll offset. TextEdit retains the selection and caret.
/// </summary>
public sealed class ExecutorHighlight : RichTextLabel
{
    public VScrollBar? ScrollBar { get; set; }
    private float? _pendingCaretBottom;

    // InsertAtCursor bypasses TextEdit's native newline scrolling. Measure the prefix with
    // the same word wrapping before SetSource replaces it with the highlighted document.
    public void MeasureNewline(string prefix)
    {
        var message = new FormattedMessage();
        message.AddText(prefix);
        SetMessage(message);
        _pendingCaretBottom = base.MeasureOverride(new Vector2(Size.X, float.PositiveInfinity)).Y * UIScale;
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        if (_pendingCaretBottom is not { } bottom || ScrollBar == null)
            return;

        _pendingCaretBottom = null;
        if (bottom > ScrollBar.ValueTarget + PixelHeight)
            ScrollBar.ValueTarget = bottom - PixelHeight;
    }

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        base.MeasureOverride(availableSize);
        return Vector2.Zero; // The document should not affect the editor viewport's size.
    }

    protected override Vector2 ArrangeOverride(Vector2 finalSize)
    {
        base.MeasureOverride(finalSize);
        return base.ArrangeOverride(finalSize);
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        var transform = handle.GetTransform();
        handle.SetTransform(Matrix3x2.CreateTranslation(0, -(ScrollBar?.Value ?? 0)) * transform);
        base.Draw(handle);
        handle.SetTransform(transform);
    }

    private static readonly Color Keyword = Color.FromHex("#E3ACFF");
    private static readonly Color Variable = Color.FromHex("#F7BCD0");
    private static readonly Color Literal = Color.FromHex("#FFCA85");
    private static readonly Color Quoted = Color.FromHex("#ADF3A5");
    private static readonly Color Comment = Color.FromHex("#9DB4C9");
    private static readonly Color Function = Color.FromHex("#79E7FF");

    public void SetSource(string source)
    {
        var message = new FormattedMessage();
        var variables = new HashSet<string>(StringComparer.Ordinal);
        var expectVariable = false;
        var plainStart = 0;
        var index = 0;
        while (index < source.Length)
        {
            var start = index;
            var current = source[index++];
            var next = index < source.Length ? source[index] : '\0';
            Color color;
            if (current == '/' && next == '/')
            {
                while (index < source.Length && source[index] != '\n')
                    index++;
                color = Comment;
            }
            else if (current == '/' && next == '*')
            {
                var end = source.IndexOf("*/", index + 1, StringComparison.Ordinal);
                index = end < 0 ? source.Length : end + 2;
                color = Comment;
            }
            else if (current is '\'' or '"' or '`')
            {
                while (index < source.Length)
                {
                    var character = source[index++];
                    if (character == current || character == '\n' && current != '`')
                        break;
                    if (character == '\\' && index < source.Length)
                        index++;
                }
                color = Quoted;
            }
            else if (char.IsDigit(current) || current == '.' && char.IsDigit(next))
            {
                while (index < source.Length && (char.IsLetterOrDigit(source[index]) || source[index] is '_' or '.'))
                    index++;
                color = Literal;
            }
            else if (char.IsLetter(current) || current is '_' or '$')
            {
                while (index < source.Length && (char.IsLetterOrDigit(source[index]) || source[index] is '_' or '$'))
                    index++;
                var word = source.AsSpan(start, index - start);
                if (expectVariable)
                    variables.Add(word.ToString());
                expectVariable = word is "var" or "let" or "const";
                color = word switch
                {
                    "true" or "false" or "null" or "undefined" or "NaN" or "Infinity" => Literal,
                    "async" or "await" or "break" or "case" or "catch" or "class" or "const" or "continue"
                        or "debugger" or "default" or "delete" or "do" or "else" or "export" or "extends"
                        or "finally" or "for" or "from" or "function" or "if" or "import" or "in" or "instanceof"
                        or "let" or "new" or "of" or "return" or "static" or "super" or "switch" or "this"
                        or "throw" or "try" or "typeof" or "var" or "void" or "while" or "with" or "yield" => Keyword,
                    _ when index < source.Length && source[index] == '(' => Function,
                    _ when variables.Contains(word.ToString()) => Variable,
                    _ => Color.White,
                };
                if (color == Color.White)
                    continue;
            }
            else
                continue;

            if (plainStart < start)
                message.AddText(source[plainStart..start]);
            message.PushColor(color);
            message.AddText(source[start..index]);
            message.Pop();
            plainStart = index;
        }

        if (plainStart < source.Length)
            message.AddText(source[plainStart..]);
        SetMessage(message, defaultColor: Color.White);
    }
}
