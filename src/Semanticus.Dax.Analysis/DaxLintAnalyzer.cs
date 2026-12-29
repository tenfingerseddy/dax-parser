using Semanticus.Dax.Syntax;
using Semanticus.Dax.Text;

namespace Semanticus.Dax.Analysis;

/// <summary>Severity of a static syntax lint finding produced by <see cref="DaxLintAnalyzer"/>.</summary>
public enum DaxLintSeverity
{
    /// <summary>Informational best-practice suggestion.</summary>
    Info = 0,

    /// <summary>Likely bug, dead code, or shadowed variable.</summary>
    Warning = 1,

    /// <summary>Invalid duplicate declaration or high-risk pattern.</summary>
    Error = 2
}

/// <summary>A single static lint finding with deterministic code, span, and actionable message.</summary>
public sealed class DaxLintIssue
{
    internal DaxLintIssue(string code, DaxLintSeverity severity, string message, TextSpan span)
    {
        Code = code;
        Severity = severity;
        Message = message;
        Span = span;
    }

    /// <summary>Rule identifier (for example <c>DAXL001</c>).</summary>
    public string Code { get; }

    /// <summary>Finding severity.</summary>
    public DaxLintSeverity Severity { get; }

    /// <summary>Plain-English description of the finding.</summary>
    public string Message { get; }

    /// <summary>Exact source span of the offending token or node.</summary>
    public TextSpan Span { get; }
}

/// <summary>
/// High-signal, zero-model static DAX linter built on <see cref="DaxScopeAnalyzer"/>.
/// Detects unused variables, unused UDF parameters, shadowed symbols, duplicate variables, and <c>IFERROR</c> usage.
/// </summary>
public static class DaxLintAnalyzer
{
    /// <summary>Unused local or query <c>VAR</c> declaration.</summary>
    public const string UnusedVariableCode = "DAXL001";

    /// <summary>Unused UDF parameter declaration.</summary>
    public const string UnusedParameterCode = "DAXL002";

    /// <summary>Inner <c>VAR</c> or parameter shadows an outer declaration.</summary>
    public const string ShadowedSymbolCode = "DAXL003";

    /// <summary>Duplicate <c>VAR</c> or parameter declared in the same scope.</summary>
    public const string DuplicateSymbolCode = "DAXL004";

    /// <summary>Use of <c>IFERROR</c> (prefer <c>DIVIDE</c> or explicit checks).</summary>
    public const string IfErrorUsageCode = "DAXL005";

    /// <summary>Runs all static lint rules on <paramref name="tree"/> and returns findings in source order.</summary>
    public static IReadOnlyList<DaxLintIssue> Analyze(DaxSyntaxTree tree, DaxScopeAnalysis? scopeAnalysis = null)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        var scope = scopeAnalysis ?? DaxScopeAnalyzer.Analyze(tree);
        var issues = new List<DaxLintIssue>();

        foreach (var sym in scope.UnusedVariables)
        {
            issues.Add(new DaxLintIssue(
                UnusedVariableCode,
                DaxLintSeverity.Warning,
                $"Variable '{sym.Name}' is declared but never used.",
                sym.NameSpan));
        }

        foreach (var sym in scope.UnusedParameters)
        {
            issues.Add(new DaxLintIssue(
                UnusedParameterCode,
                DaxLintSeverity.Warning,
                $"UDF parameter '{sym.Name}' is declared but never used.",
                sym.NameSpan));
        }

        foreach (var sym in scope.ShadowedSymbols)
        {
            issues.Add(new DaxLintIssue(
                ShadowedSymbolCode,
                DaxLintSeverity.Warning,
                $"'{sym.Name}' shadows an outer declaration of the same name.",
                sym.NameSpan));
        }

        foreach (var sym in scope.DuplicateSymbols)
        {
            issues.Add(new DaxLintIssue(
                DuplicateSymbolCode,
                DaxLintSeverity.Error,
                $"Duplicate declaration of '{sym.Name}' in the same scope.",
                sym.NameSpan));
        }

        foreach (var call in tree.Root.GetFunctionCalls("IFERROR"))
        {
            issues.Add(new DaxLintIssue(
                IfErrorUsageCode,
                DaxLintSeverity.Info,
                "Avoid IFERROR; prefer DIVIDE or explicit ISBLANK/IF checks for better query engine performance.",
                call.Span));
        }

        issues.Sort((a, b) => a.Span.Start.CompareTo(b.Span.Start));
        return issues;
    }
}
