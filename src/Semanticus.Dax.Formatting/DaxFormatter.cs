using Semanticus.Dax.Formatting.Internal;
using Semanticus.Dax.Syntax;
using Semanticus.Dax.Text;

namespace Semanticus.Dax.Formatting;

/// <summary>
/// Offline, zero-network, comment-preserving DAX formatter built on <see cref="DaxSyntaxTree"/>.
/// </summary>
public static class DaxFormatter
{
    /// <summary>Formats a DAX expression, query, UDF body, visual calculation, or formula definition.</summary>
    public static string Format(string source, DaxFormatOptions? options = null, CancellationToken cancellationToken = default)
        => FormatWithResult(source, options, cancellationToken).FormattedText;

    /// <summary>Formats an already-parsed <see cref="DaxSyntaxTree"/>.</summary>
    public static string Format(DaxSyntaxTree tree, DaxFormatOptions? options = null, CancellationToken cancellationToken = default)
        => FormatWithResult(tree, options, cancellationToken).FormattedText;

    /// <summary>Formats a DAX expression using <see cref="DaxSourceKind.Expression"/>.</summary>
    public static string FormatExpression(string source, DaxFormatOptions? options = null, CancellationToken cancellationToken = default)
        => Format(source, (options ?? DaxFormatOptions.Default) with { SourceKind = DaxSourceKind.Expression }, cancellationToken);

    /// <summary>Formats a DAX query using <see cref="DaxSourceKind.Query"/>.</summary>
    public static string FormatQuery(string source, DaxFormatOptions? options = null, CancellationToken cancellationToken = default)
        => Format(source, (options ?? DaxFormatOptions.Default) with { SourceKind = DaxSourceKind.Query }, cancellationToken);

    /// <summary>Formats a DAX user-defined function body using <see cref="DaxSourceKind.UdfBody"/>.</summary>
    public static string FormatUdfBody(string source, DaxFormatOptions? options = null, CancellationToken cancellationToken = default)
        => Format(source, (options ?? DaxFormatOptions.Default) with { SourceKind = DaxSourceKind.UdfBody }, cancellationToken);

    /// <summary>Formats a DAX visual calculation using <see cref="DaxSourceKind.VisualCalculation"/>.</summary>
    public static string FormatVisualCalculation(string source, DaxFormatOptions? options = null, CancellationToken cancellationToken = default)
        => Format(source, (options ?? DaxFormatOptions.Default) with { SourceKind = DaxSourceKind.VisualCalculation }, cancellationToken);

    /// <summary>Formats a standalone DAX formula definition using <see cref="DaxSourceKind.FormulaDefinition"/>.</summary>
    public static string FormatFormulaDefinition(string source, DaxFormatOptions? options = null, CancellationToken cancellationToken = default)
        => Format(source, (options ?? DaxFormatOptions.Default) with { SourceKind = DaxSourceKind.FormulaDefinition }, cancellationToken);

    /// <summary>
    /// Formats <paramref name="source"/> and returns structured metadata including whether text changed,
    /// parser diagnostics, and the minimal <see cref="TextChange"/> patch for editor integration.
    /// </summary>
    public static DaxFormatResult FormatWithResult(
        string source,
        DaxFormatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));

        var effectiveOptions = options ?? DaxFormatOptions.Default;
        effectiveOptions.Validate();

        var sourceKind = effectiveOptions.SourceKind ?? DetectSourceKind(source);
        var hasLeadingEquals = StartsWithEquals(source);
        var parseOptions = effectiveOptions.ParseOptions is { } custom
            ? new DaxParseOptions
            {
                LanguageVersion = custom.LanguageVersion,
                SourceKind = sourceKind,
                AllowLeadingEquals = custom.AllowLeadingEquals || hasLeadingEquals,
                TargetCapabilities = custom.TargetCapabilities,
                MaximumNestingDepth = custom.MaximumNestingDepth
            }
            : new DaxParseOptions
            {
                SourceKind = sourceKind,
                AllowLeadingEquals = hasLeadingEquals
            };

        var sourceText = DaxSourceText.From(source);
        var tree = DaxSyntaxTree.Parse(sourceText, parseOptions, cancellationToken);
        return FormatWithResultCore(source, sourceText, tree, sourceKind, effectiveOptions, cancellationToken);
    }

    /// <summary>
    /// Formats an already-parsed <see cref="DaxSyntaxTree"/> and returns structured metadata including
    /// minimal <see cref="TextChange"/> edits and parser diagnostics.
    /// </summary>
    public static DaxFormatResult FormatWithResult(
        DaxSyntaxTree tree,
        DaxFormatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        var effectiveOptions = options ?? DaxFormatOptions.Default;
        effectiveOptions.Validate();

        var source = tree.Text.ToString();
        return FormatWithResultCore(source, tree.Text, tree, tree.Options.SourceKind, effectiveOptions, cancellationToken);
    }

    private static DaxFormatResult FormatWithResultCore(
        string original,
        DaxSourceText sourceText,
        DaxSyntaxTree tree,
        DaxSourceKind sourceKind,
        DaxFormatOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = tree.GetDiagnostics();
        var hasErrors = false;
        for (var i = 0; i < diagnostics.Count; i++)
        {
            if (diagnostics[i].Severity == DaxDiagnosticSeverity.Error)
            {
                hasErrors = true;
                break;
            }
        }

        if (hasErrors && !options.FormatOnSyntaxError)
        {
            return new DaxFormatResult(
                original,
                changed: false,
                skippedDueToErrors: true,
                sourceKind,
                diagnostics,
                new TextChange(new TextSpan(0, 0), string.Empty));
        }

        if (string.IsNullOrWhiteSpace(original))
        {
            return new DaxFormatResult(
                original,
                changed: false,
                skippedDueToErrors: false,
                sourceKind,
                diagnostics,
                new TextChange(new TextSpan(0, 0), string.Empty));
        }

        var builder = new DaxDocBuilder(options);
        var doc = builder.BuildRoot(tree.Root);
        cancellationToken.ThrowIfCancellationRequested();

        var formatted = DocPrinter.Print(doc, options);
        var changed = !string.Equals(original, formatted, StringComparison.Ordinal);
        var minimalChange = changed
            ? sourceText.GetTextChange(DaxSourceText.From(formatted))
            : new TextChange(new TextSpan(0, 0), string.Empty);

        return new DaxFormatResult(
            formatted,
            changed,
            skippedDueToErrors: false,
            sourceKind,
            diagnostics,
            minimalChange);
    }

    /// <summary>
    /// Infers the <see cref="DaxSourceKind"/> from the first non-trivia token of <paramref name="source"/>.
    /// </summary>
    public static DaxSourceKind DetectSourceKind(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return DaxSourceKind.Expression;

        var i = SkipWhitespaceAndComments(source, 0);
        if (i >= source.Length)
            return DaxSourceKind.Expression;

        var ch = source[i];
        if (ch == '(')
            return LooksLikeUdfBody(source, i) ? DaxSourceKind.UdfBody : DaxSourceKind.Expression;

        if (char.IsLetter(ch) || ch == '_')
        {
            var start = i;
            i++;
            while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_'))
                i++;

            var word = source.AsSpan(start, i - start);
            if (word.Equals("DEFINE", StringComparison.OrdinalIgnoreCase) ||
                word.Equals("EVALUATE", StringComparison.OrdinalIgnoreCase))
            {
                return DaxSourceKind.Query;
            }

            if (word.Equals("MEASURE", StringComparison.OrdinalIgnoreCase) ||
                word.Equals("COLUMN", StringComparison.OrdinalIgnoreCase) ||
                word.Equals("TABLE", StringComparison.OrdinalIgnoreCase))
            {
                // Distinguish formula definition header ("MEASURE 'Sales'[X] = ...") from a call like TABLE(...).
                var next = SkipWhitespaceAndComments(source, i);
                if (next < source.Length && source[next] != '(')
                    return DaxSourceKind.FormulaDefinition;
            }
        }

        return DaxSourceKind.Expression;
    }

    private static bool StartsWithEquals(string source)
    {
        var i = SkipWhitespaceAndComments(source, 0);
        return i < source.Length && source[i] == '=';
    }

    private static bool LooksLikeUdfBody(string source, int openParenIndex)
    {
        var depth = 0;
        var i = openParenIndex;
        while (i < source.Length)
        {
            i = SkipWhitespaceAndComments(source, i);
            if (i >= source.Length) return false;

            var c = source[i];
            if (c == '(') { depth++; i++; continue; }
            if (c == ')')
            {
                depth--;
                i++;
                if (depth == 0)
                {
                    var next = SkipWhitespaceAndComments(source, i);
                    return next + 1 < source.Length && source[next] == '=' && source[next + 1] == '>';
                }
                continue;
            }
            if (c == '"' || c == '\'')
            {
                i = SkipDelimited(source, i, c);
                continue;
            }
            if (c == '[')
            {
                i = SkipBracketed(source, i);
                continue;
            }
            i++;
        }
        return false;
    }

    private static int SkipWhitespaceAndComments(string s, int i)
    {
        while (i < s.Length)
        {
            if (char.IsWhiteSpace(s[i])) { i++; continue; }
            if (i + 1 < s.Length && ((s[i] == '/' && s[i + 1] == '/') || (s[i] == '-' && s[i + 1] == '-')))
            {
                i += 2;
                while (i < s.Length && s[i] != '\n' && s[i] != '\r') i++;
                continue;
            }
            if (i + 1 < s.Length && s[i] == '/' && s[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < s.Length && !(s[i] == '*' && s[i + 1] == '/')) i++;
                i = i + 1 < s.Length ? i + 2 : s.Length;
                continue;
            }
            break;
        }
        return i;
    }

    private static int SkipDelimited(string s, int i, char quote)
    {
        i++;
        while (i < s.Length)
        {
            if (s[i] == quote)
            {
                i++;
                if (i < s.Length && s[i] == quote) { i++; continue; }
                break;
            }
            i++;
        }
        return i;
    }

    private static int SkipBracketed(string s, int i)
    {
        i++;
        while (i < s.Length)
        {
            if (s[i] == ']')
            {
                i++;
                if (i < s.Length && s[i] == ']') { i++; continue; }
                break;
            }
            i++;
        }
        return i;
    }
}
