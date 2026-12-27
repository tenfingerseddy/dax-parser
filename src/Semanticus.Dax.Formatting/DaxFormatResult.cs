using Semanticus.Dax.Syntax;
using Semanticus.Dax.Text;

namespace Semanticus.Dax.Formatting;

/// <summary>Structured outcome of a <see cref="DaxFormatter"/> run, including minimal edit span and parser diagnostics.</summary>
public sealed class DaxFormatResult
{
    internal DaxFormatResult(
        string formattedText,
        bool changed,
        bool skippedDueToErrors,
        DaxSourceKind sourceKind,
        IReadOnlyList<DaxDiagnostic> diagnostics,
        TextChange minimalChange)
    {
        FormattedText = formattedText;
        Changed = changed;
        SkippedDueToErrors = skippedDueToErrors;
        SourceKind = sourceKind;
        Diagnostics = diagnostics;
        MinimalChange = minimalChange;
    }

    /// <summary>The formatted DAX source text (or the original text when unchanged or skipped due to errors).</summary>
    public string FormattedText { get; }

    /// <summary><c>true</c> if <see cref="FormattedText"/> differs from the original input.</summary>
    public bool Changed { get; }

    /// <summary><c>true</c> if formatting was skipped because the input contained syntax errors and <see cref="DaxFormatOptions.FormatOnSyntaxError"/> was <c>false</c>.</summary>
    public bool SkippedDueToErrors { get; }

    /// <summary>The <see cref="DaxSourceKind"/> used to parse and format the input.</summary>
    public DaxSourceKind SourceKind { get; }

    /// <summary>Diagnostics reported while parsing the original input.</summary>
    public IReadOnlyList<DaxDiagnostic> Diagnostics { get; }

    /// <summary>Minimal <see cref="TextChange"/> transforming the original source text into <see cref="FormattedText"/>.</summary>
    public TextChange MinimalChange { get; }
}
