using Semanticus.Dax.Syntax;

namespace Semanticus.Dax.Formatting;

/// <summary>Configuration options for offline DAX formatting.</summary>
public sealed record DaxFormatOptions
{
    /// <summary>
    /// Modern Power BI / Fabric DAX Query View style: 4-space indentation, 88-character line width,
    /// compact call parentheses (<c>SUM('Sales'[Amount])</c>), uppercase keywords, LF line endings.
    /// </summary>
    public static DaxFormatOptions Default { get; } = new();

    /// <summary>
    /// Classic SQLBI DAX Formatter style: 4-space indentation, 80-character line width,
    /// spaced call parentheses (<c>SUM ( 'Sales'[Amount] )</c>), uppercase keywords, LF line endings.
    /// </summary>
    public static DaxFormatOptions Sqlbi { get; } = new()
    {
        MaxLineLength = 80,
        SpaceBeforeOpenParen = true,
        SpaceInsideParentheses = true
    };

    /// <summary>Number of spaces per indentation level when <see cref="UseTabs"/> is <c>false</c>. Default is 4.</summary>
    public int IndentSize { get; init; } = 4;

    /// <summary>When <c>true</c>, emits a tab character (<c>\t</c>) per indentation level instead of spaces. Default is <c>false</c>.</summary>
    public bool UseTabs { get; init; }

    /// <summary>Target maximum line length before calls, lists, and binary chains wrap across lines. Default is 88.</summary>
    public int MaxLineLength { get; init; } = 88;

    /// <summary>Line ending sequence used in formatted output (typically <c>"\n"</c> or <c>"\r\n"</c>). Default is <c>"\n"</c>.</summary>
    public string NewLine { get; init; } = "\n";

    /// <summary>When <c>true</c>, inserts a space between a function name and its opening parenthesis: <c>SUM (...)</c>. Default is <c>false</c>.</summary>
    public bool SpaceBeforeOpenParen { get; init; }

    /// <summary>When <c>true</c>, inserts spaces inside non-empty call and grouping parentheses: <c>( x )</c>. Default is <c>false</c>.</summary>
    public bool SpaceInsideParentheses { get; init; }

    /// <summary>When <c>true</c>, places commas at the start of wrapped argument/list lines rather than at the end. Default is <c>false</c>.</summary>
    public bool LeadingCommas { get; init; }

    /// <summary>Casing policy applied to DAX keyword tokens. Default is <see cref="DaxKeywordCasing.Uppercase"/>.</summary>
    public DaxKeywordCasing KeywordCasing { get; init; } = DaxKeywordCasing.Uppercase;

    /// <summary>
    /// When <c>false</c> (default), input with syntax errors is returned unchanged with <see cref="DaxFormatResult.SkippedDueToErrors"/> set to <c>true</c>.
    /// When <c>true</c>, best-effort formatting runs while preserving all tokens, comments, and recovery spans.
    /// </summary>
    public bool FormatOnSyntaxError { get; init; }

    /// <summary>Optional explicit <see cref="DaxSourceKind"/>. When <c>null</c>, <see cref="DaxFormatter"/> infers the kind automatically.</summary>
    public DaxSourceKind? SourceKind { get; init; }

    /// <summary>Optional parser options forwarded to <see cref="DaxSyntaxTree"/>.</summary>
    public DaxParseOptions? ParseOptions { get; init; }

    internal void Validate()
    {
        if (IndentSize < 1 || IndentSize > 16)
            throw new ArgumentOutOfRangeException(nameof(IndentSize), IndentSize, "IndentSize must be between 1 and 16.");
        if (MaxLineLength < 20 || MaxLineLength > 1000)
            throw new ArgumentOutOfRangeException(nameof(MaxLineLength), MaxLineLength, "MaxLineLength must be between 20 and 1000.");
        if (string.IsNullOrEmpty(NewLine))
            throw new ArgumentException("NewLine must be a non-empty string.", nameof(NewLine));
    }
}
