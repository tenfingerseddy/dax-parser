using System.Text;

namespace Semanticus.Dax.Formatting.Internal;

/// <summary>
/// Iterative, stack-safe Wadler-Lindig layout engine. Handles width-aware group fitting,
/// line-comment line-break absorption (preventing duplicate newlines and preserving idempotency),
/// and clean indentation without trailing whitespace.
/// </summary>
internal static class DocPrinter
{
    private enum Mode : byte
    {
        Flat,
        Break
    }

    private readonly struct Command(int indent, Mode mode, Doc doc)
    {
        internal int Indent { get; } = indent;
        internal Mode Mode { get; } = mode;
        internal Doc Doc { get; } = doc;
    }

    internal static string Print(Doc root, DaxFormatOptions options)
    {
        var sb = new StringBuilder(256);
        var stack = new Stack<Command>(64);
        var fitStack = new Stack<(Mode Mode, Doc Doc)>(64);

        var maxWidth = options.MaxLineLength;
        var indentSize = options.IndentSize;
        var useTabs = options.UseTabs;
        var newLine = options.NewLine;

        var column = 0;
        var atLineStart = true;
        var pendingIndent = 0;
        var pendingLineBreak = false;
        var pendingBlankLine = false;

        stack.Push(new Command(0, Mode.Break, root));

        while (stack.Count > 0)
        {
            var cmd = stack.Pop();
            switch (cmd.Doc)
            {
                case EmptyDoc:
                    break;

                case TextDoc text:
                {
                    if (pendingLineBreak)
                    {
                        EmitNewLine(sb, newLine, pendingBlankLine);
                        pendingLineBreak = false;
                        pendingBlankLine = false;
                        atLineStart = true;
                        column = 0;
                        pendingIndent = cmd.Indent;
                        if (text.Value == " ")
                            break;
                    }

                    if (atLineStart)
                    {
                        if (text.Value == " ")
                            break;
                        EmitIndent(sb, pendingIndent, indentSize, useTabs);
                        column = pendingIndent * indentSize;
                        atLineStart = false;
                    }

                    sb.Append(text.Value);
                    var lastNl = text.Value.LastIndexOf('\n');
                    if (lastNl >= 0)
                        column = text.Value.Length - lastNl - 1;
                    else
                        column += text.Value.Length;
                    break;
                }

                case LineCommentDoc comment:
                {
                    if (pendingLineBreak)
                    {
                        EmitNewLine(sb, newLine, pendingBlankLine);
                        pendingLineBreak = false;
                        pendingBlankLine = false;
                        atLineStart = true;
                        column = 0;
                        pendingIndent = cmd.Indent;
                    }

                    if (atLineStart)
                    {
                        EmitIndent(sb, pendingIndent, indentSize, useTabs);
                        column = pendingIndent * indentSize;
                        atLineStart = false;
                    }

                    sb.Append(comment.Value);
                    column += comment.Value.Length;
                    pendingLineBreak = true;
                    break;
                }

                case LineDoc line:
                {
                    if (line.Kind == LineKind.Blank)
                    {
                        if (!atLineStart || pendingLineBreak)
                        {
                            TrimTrailingSpaces(sb);
                            sb.Append(newLine);
                            sb.Append(newLine);
                        }
                        else if (sb.Length > 0 && !EndsWithDoubleNewLine(sb, newLine))
                        {
                            sb.Append(newLine);
                        }
                        pendingLineBreak = false;
                        pendingBlankLine = false;
                        atLineStart = true;
                        column = 0;
                        pendingIndent = cmd.Indent;
                        break;
                    }

                    var shouldBreak = line.Kind == LineKind.Hard || cmd.Mode == Mode.Break || pendingLineBreak;
                    if (shouldBreak)
                    {
                        if (!atLineStart || pendingLineBreak)
                        {
                            EmitNewLine(sb, newLine, pendingBlankLine);
                        }
                        pendingLineBreak = false;
                        pendingBlankLine = false;
                        atLineStart = true;
                        column = 0;
                        pendingIndent = cmd.Indent;
                    }
                    else if (line.Kind == LineKind.SpaceOrBreak && !atLineStart)
                    {
                        sb.Append(' ');
                        column++;
                    }
                    break;
                }

                case ConcatDoc concat:
                {
                    var parts = concat.Parts;
                    for (var i = parts.Length - 1; i >= 0; i--)
                        stack.Push(new Command(cmd.Indent, cmd.Mode, parts[i]));
                    break;
                }

                case IndentDoc indent:
                    stack.Push(new Command(cmd.Indent + 1, cmd.Mode, indent.Content));
                    break;

                case IfBreakDoc ifBreak:
                    stack.Push(new Command(cmd.Indent, cmd.Mode, cmd.Mode == Mode.Break ? ifBreak.WhenBroken : ifBreak.WhenFlat));
                    break;

                case GroupDoc group:
                {
                    if (group.ShouldBreak || pendingLineBreak)
                    {
                        stack.Push(new Command(cmd.Indent, Mode.Break, group.Content));
                    }
                    else
                    {
                        var effectiveColumn = atLineStart ? pendingIndent * indentSize : column;
                        var remaining = maxWidth - effectiveColumn;
                        var mode = remaining >= 0 && Fits(remaining, group.Content, fitStack)
                            ? Mode.Flat
                            : Mode.Break;
                        stack.Push(new Command(cmd.Indent, mode, group.Content));
                    }
                    break;
                }
            }
        }

        TrimTrailingSpaces(sb);
        return sb.ToString();
    }

    private static bool Fits(int remaining, Doc doc, Stack<(Mode Mode, Doc Doc)> fitStack)
    {
        fitStack.Clear();
        fitStack.Push((Mode.Flat, doc));

        while (fitStack.Count > 0)
        {
            if (remaining < 0) return false;

            var (mode, current) = fitStack.Pop();
            switch (current)
            {
                case EmptyDoc:
                    break;

                case TextDoc text:
                    if (text.Value.IndexOf('\n') >= 0 || text.Value.IndexOf('\r') >= 0)
                        return false;
                    remaining -= text.Value.Length;
                    break;

                case LineCommentDoc:
                    return false;

                case LineDoc line:
                    if (line.Kind is LineKind.Hard or LineKind.Blank)
                        return false;
                    if (line.Kind == LineKind.SpaceOrBreak)
                        remaining -= 1;
                    break;

                case ConcatDoc concat:
                {
                    var parts = concat.Parts;
                    for (var i = parts.Length - 1; i >= 0; i--)
                        fitStack.Push((mode, parts[i]));
                    break;
                }

                case IndentDoc indent:
                    fitStack.Push((mode, indent.Content));
                    break;

                case GroupDoc group:
                    if (group.ShouldBreak)
                        return false;
                    fitStack.Push((Mode.Flat, group.Content));
                    break;

                case IfBreakDoc ifBreak:
                    fitStack.Push((mode, mode == Mode.Break ? ifBreak.WhenBroken : ifBreak.WhenFlat));
                    break;
            }
        }

        return remaining >= 0;
    }

    private static void EmitIndent(StringBuilder sb, int level, int indentSize, bool useTabs)
    {
        if (level <= 0) return;
        if (useTabs)
            sb.Append('\t', level);
        else
            sb.Append(' ', level * indentSize);
    }

    private static void EmitNewLine(StringBuilder sb, string newLine, bool extraBlank)
    {
        TrimTrailingSpaces(sb);
        sb.Append(newLine);
        if (extraBlank)
            sb.Append(newLine);
    }

    private static void TrimTrailingSpaces(StringBuilder sb)
    {
        while (sb.Length > 0 && sb[sb.Length - 1] is ' ' or '\t')
            sb.Length--;
    }

    private static bool EndsWithDoubleNewLine(StringBuilder sb, string newLine)
    {
        var doubleLen = newLine.Length * 2;
        if (sb.Length < doubleLen) return false;
        for (var i = 0; i < newLine.Length; i++)
        {
            if (sb[sb.Length - newLine.Length + i] != newLine[i]) return false;
            if (sb[sb.Length - doubleLen + i] != newLine[i]) return false;
        }
        return true;
    }
}
