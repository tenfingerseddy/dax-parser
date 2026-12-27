namespace Semanticus.Dax.Formatting.Internal;

/// <summary>
/// Wadler-Lindig document algebra for width-aware, deterministic, comment-preserving DAX formatting.
/// </summary>
internal abstract class Doc
{
    internal static readonly Doc Empty = new EmptyDoc();
    internal static readonly Doc Space = new TextDoc(" ");
    internal static readonly Doc Line = new LineDoc(LineKind.SpaceOrBreak);
    internal static readonly Doc SoftLine = new LineDoc(LineKind.EmptyOrBreak);
    internal static readonly Doc HardLine = new LineDoc(LineKind.Hard);
    internal static readonly Doc BlankLine = new LineDoc(LineKind.Blank);

    internal static Doc Text(string value)
        => string.IsNullOrEmpty(value) ? Empty : new TextDoc(value);

    internal static Doc LineComment(string value)
        => new LineCommentDoc(value);

    internal static Doc Concat(params Doc[] parts)
    {
        if (parts.Length == 0) return Empty;
        if (parts.Length == 1) return parts[0];
        return new ConcatDoc(parts);
    }

    internal static Doc Concat(List<Doc> parts)
    {
        if (parts.Count == 0) return Empty;
        if (parts.Count == 1) return parts[0];
        return new ConcatDoc(parts.ToArray());
    }

    internal static Doc Indent(Doc content)
        => ReferenceEquals(content, Empty) ? Empty : new IndentDoc(content);

    internal static Doc Group(Doc content, bool shouldBreak = false)
        => ReferenceEquals(content, Empty) ? Empty : new GroupDoc(content, shouldBreak);

    internal static Doc IfBreak(Doc whenBroken, Doc whenFlat)
        => new IfBreakDoc(whenBroken, whenFlat);
}

internal enum LineKind : byte
{
    SpaceOrBreak,
    EmptyOrBreak,
    Hard,
    Blank
}

internal sealed class EmptyDoc : Doc;

internal sealed class TextDoc(string value) : Doc
{
    internal string Value { get; } = value;
}

internal sealed class LineCommentDoc(string value) : Doc
{
    internal string Value { get; } = value;
}

internal sealed class LineDoc(LineKind kind) : Doc
{
    internal LineKind Kind { get; } = kind;
}

internal sealed class ConcatDoc(Doc[] parts) : Doc
{
    internal Doc[] Parts { get; } = parts;
}

internal sealed class IndentDoc(Doc content) : Doc
{
    internal Doc Content { get; } = content;
}

internal sealed class GroupDoc(Doc content, bool shouldBreak) : Doc
{
    internal Doc Content { get; } = content;
    internal bool ShouldBreak { get; } = shouldBreak;
}

internal sealed class IfBreakDoc(Doc whenBroken, Doc whenFlat) : Doc
{
    internal Doc WhenBroken { get; } = whenBroken;
    internal Doc WhenFlat { get; } = whenFlat;
}
