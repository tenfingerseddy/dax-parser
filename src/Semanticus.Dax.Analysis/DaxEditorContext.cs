using System.Text;
using Semanticus.Dax.Syntax;
using Semanticus.Dax.Text;

namespace Semanticus.Dax.Analysis;

/// <summary>
/// Editor and AI-agent context resolved at a specific cursor offset inside a <see cref="DaxSyntaxTree"/>.
/// </summary>
public sealed class DaxEditorContext
{
    internal DaxEditorContext(
        int offset,
        int line,
        int column,
        SyntaxToken token,
        SyntaxNode? enclosingNode,
        CallExpressionSyntax? enclosingCall,
        int activeArgumentIndex,
        IReadOnlyList<DaxSymbol> inScopeSymbols,
        DaxSymbol? symbolAtCursor,
        bool isInsideComment,
        bool isInsideStringLiteral)
    {
        Offset = offset;
        Line = line;
        Column = column;
        Token = token;
        EnclosingNode = enclosingNode;
        EnclosingCall = enclosingCall;
        ActiveArgumentIndex = activeArgumentIndex;
        InScopeSymbols = inScopeSymbols;
        SymbolAtCursor = symbolAtCursor;
        IsInsideComment = isInsideComment;
        IsInsideStringLiteral = isInsideStringLiteral;
    }

    /// <summary>0-based character offset in the source buffer.</summary>
    public int Offset { get; }

    /// <summary>1-based line number.</summary>
    public int Line { get; }

    /// <summary>1-based column number.</summary>
    public int Column { get; }

    /// <summary>The token at or adjacent to <see cref="Offset"/>.</summary>
    public SyntaxToken Token { get; }

    /// <summary>The innermost syntax node enclosing <see cref="Offset"/>.</summary>
    public SyntaxNode? EnclosingNode { get; }

    /// <summary>The nearest enclosing function/UDF call, if the cursor sits inside an argument list.</summary>
    public CallExpressionSyntax? EnclosingCall { get; }

    /// <summary>0-based active argument index inside <see cref="EnclosingCall"/>, or <c>-1</c> if not inside a call argument list.</summary>
    public int ActiveArgumentIndex { get; }

    /// <summary>All locally declared symbols visible at <see cref="Offset"/> (inner shadowed bindings win).</summary>
    public IReadOnlyList<DaxSymbol> InScopeSymbols { get; }

    /// <summary>The locally declared symbol under the cursor (declaration or reference), if any.</summary>
    public DaxSymbol? SymbolAtCursor { get; }

    /// <summary><c>true</c> if the cursor falls inside a comment trivia span.</summary>
    public bool IsInsideComment { get; }

    /// <summary><c>true</c> if the cursor falls inside a string literal token.</summary>
    public bool IsInsideStringLiteral { get; }

    /// <summary>Computes full editor and scope context at <paramref name="offset"/> in <paramref name="tree"/>.</summary>
    public static DaxEditorContext AtOffset(DaxSyntaxTree tree, int offset, DaxScopeAnalysis? analysis = null)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        var length = tree.Text.Length;
        var clamped = Math.Clamp(offset, 0, length);
        var (line, col) = ComputeLineColumn(tree.Text, clamped);

        var token = tree.Root.FindToken(clamped, findInsideTrivia: false);
        var enclosingNode = token.Parent;
        var isComment = IsOffsetInsideComment(token, clamped);
        var isString = token.Kind == SyntaxKind.StringLiteralToken
            && clamped > token.Span.Start && clamped < token.Span.End;

        CallExpressionSyntax? enclosingCall = null;
        var activeArgIndex = -1;

        var call = enclosingNode?.FirstAncestorOrSelf<CallExpressionSyntax>();
        while (call is not null)
        {
            var argList = call.ArgumentList;
            if (clamped >= argList.OpenParenToken.Span.End && clamped <= argList.CloseParenToken.Span.Start)
            {
                enclosingCall = call;
                activeArgIndex = ComputeArgumentIndex(argList, clamped);
                break;
            }
            call = call.Parent?.FirstAncestorOrSelf<CallExpressionSyntax>();
        }

        var scope = analysis ?? DaxScopeAnalyzer.Analyze(tree);
        var inScope = scope.GetSymbolsInScopeAt(clamped);
        var atCursor = scope.FindSymbolAtOffset(clamped);

        return new DaxEditorContext(
            clamped,
            line,
            col,
            token,
            enclosingNode,
            enclosingCall,
            activeArgIndex,
            inScope,
            atCursor,
            isComment,
            isString);
    }

    private static int ComputeArgumentIndex(ArgumentListSyntax argList, int offset)
    {
        var index = 0;
        var args = argList.Arguments;
        for (var i = 0; i < args.SeparatorCount; i++)
        {
            var sep = args.GetSeparator(i);
            if (offset >= sep.Span.End)
                index++;
            else
                break;
        }
        return index;
    }

    private static bool IsOffsetInsideComment(SyntaxToken token, int offset)
    {
        foreach (var t in token.LeadingTrivia)
            if (DaxSyntaxFacts.IsCommentTrivia(t.Kind) && offset >= t.FullSpan.Start && offset <= t.FullSpan.End)
                return true;
        foreach (var t in token.TrailingTrivia)
            if (DaxSyntaxFacts.IsCommentTrivia(t.Kind) && offset >= t.FullSpan.Start && offset <= t.FullSpan.End)
                return true;
        return false;
    }

    internal static (int Line, int Column) ComputeLineColumn(DaxSourceText text, int offset)
    {
        var pos = text.GetLinePosition(Math.Clamp(offset, 0, text.Length));
        return (pos.Line + 1, pos.Character + 1);
    }
}

/// <summary>Human- and AI-agent-friendly explanation of a <see cref="DaxDiagnostic"/> with source excerpt and fix hint.</summary>
public sealed class DaxDiagnosticExplanation
{
    internal DaxDiagnosticExplanation(
        DaxDiagnostic diagnostic,
        int line,
        int column,
        int endLine,
        int endColumn,
        string sourceLine,
        string formattedExcerpt,
        string suggestion)
    {
        Diagnostic = diagnostic;
        Line = line;
        Column = column;
        EndLine = endLine;
        EndColumn = endColumn;
        SourceLine = sourceLine;
        FormattedExcerpt = formattedExcerpt;
        Suggestion = suggestion;
    }

    /// <summary>The underlying syntax or lexical diagnostic.</summary>
    public DaxDiagnostic Diagnostic { get; }

    /// <summary>1-based start line.</summary>
    public int Line { get; }

    /// <summary>1-based start column.</summary>
    public int Column { get; }

    /// <summary>1-based end line.</summary>
    public int EndLine { get; }

    /// <summary>1-based end column.</summary>
    public int EndColumn { get; }

    /// <summary>The source line where the diagnostic starts.</summary>
    public string SourceLine { get; }

    /// <summary>Multi-line human-readable excerpt showing the line number, code line, caret underline, and message.</summary>
    public string FormattedExcerpt { get; }

    /// <summary>Actionable plain-English fix suggestion for the diagnostic code.</summary>
    public string Suggestion { get; }
}

/// <summary>Produces structured, underlined source excerpts and actionable fix suggestions for <see cref="DaxDiagnostic"/> entries.</summary>
public static class DaxDiagnosticExplainer
{
    /// <summary>Explains every diagnostic reported by <paramref name="tree"/>.</summary>
    public static IReadOnlyList<DaxDiagnosticExplanation> ExplainAll(DaxSyntaxTree tree)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        var diagnostics = tree.GetDiagnostics();
        var results = new DaxDiagnosticExplanation[diagnostics.Count];
        for (var i = 0; i < diagnostics.Count; i++)
            results[i] = Explain(tree.Text, diagnostics[i]);
        return results;
    }

    /// <summary>Explains a single <paramref name="diagnostic"/> against <paramref name="text"/>.</summary>
    public static DaxDiagnosticExplanation Explain(DaxSourceText text, DaxDiagnostic diagnostic)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (diagnostic is null) throw new ArgumentNullException(nameof(diagnostic));

        var (line, col) = DaxEditorContext.ComputeLineColumn(text, diagnostic.Span.Start);
        var (endLine, endCol) = DaxEditorContext.ComputeLineColumn(text, diagnostic.Span.End);

        var raw = text.ToString();
        var lineIndex = line - 1;
        var sourceLine = ExtractLine(raw, lineIndex);

        var caretLength = line == endLine ? Math.Max(1, endCol - col) : Math.Max(1, sourceLine.Length - (col - 1));
        var lineNumText = line.ToString();
        var gutterPad = new string(' ', lineNumText.Length);

        var sb = new StringBuilder();
        sb.Append(diagnostic.Code).Append(" (").Append(line).Append(',').Append(col).Append("): ").AppendLine(diagnostic.Message);
        sb.Append(lineNumText).Append(" | ").AppendLine(sourceLine);
        sb.Append(gutterPad).Append(" | ").Append(' ', Math.Max(0, col - 1)).Append('^', caretLength);

        var suggestion = GetSuggestion(diagnostic.Code);
        return new DaxDiagnosticExplanation(diagnostic, line, col, endLine, endCol, sourceLine, sb.ToString(), suggestion);
    }

    private static string ExtractLine(string source, int targetLineIndex)
    {
        var currentLine = 0;
        var start = 0;
        for (var i = 0; i < source.Length; i++)
        {
            if (currentLine == targetLineIndex)
            {
                var end = i;
                while (end < source.Length && source[end] != '\n' && source[end] != '\r')
                    end++;
                return source.Substring(start, end - start);
            }
            if (source[i] == '\r')
            {
                if (i + 1 < source.Length && source[i + 1] == '\n') i++;
                currentLine++;
                start = i + 1;
            }
            else if (source[i] == '\n')
            {
                currentLine++;
                start = i + 1;
            }
        }
        return currentLine == targetLineIndex && start <= source.Length
            ? source.Substring(start)
            : string.Empty;
    }

    private static string GetSuggestion(string code) => code switch
    {
        DaxParserDiagnosticCodes.ExpressionExpected => "Provide a valid DAX expression (literal, reference, function call, or VAR block).",
        DaxParserDiagnosticCodes.CloseParenExpected => "Add the matching closing parenthesis ')' to finish the call or grouped expression.",
        DaxParserDiagnosticCodes.CloseBraceExpected => "Add the matching closing brace '}' to finish the table constructor.",
        DaxParserDiagnosticCodes.ReturnExpected => "Add a RETURN clause and result expression after the VAR declaration(s).",
        DaxParserDiagnosticCodes.VariableNameExpected => "Provide an unquoted DAX variable identifier after VAR (for example, VAR TotalSales = ...).",
        DaxParserDiagnosticCodes.VariableNameCannotBeDelimited => "Remove quotes or brackets from the VAR name; DAX variable names must be bare identifiers.",
        DaxParserDiagnosticCodes.EvaluateStatementExpected => "Add at least one EVALUATE <table expression> statement to the DAX query.",
        DaxParserDiagnosticCodes.QualifiedDefinitionNameExpected => "Qualify the MEASURE or COLUMN target with a table name, such as 'Sales'[Total].",
        DaxParserDiagnosticCodes.TableNameExpected => "Use a bare or single-quoted table name (without square brackets) after DEFINE TABLE.",
        DaxParserDiagnosticCodes.FunctionNameExpected => "Use a bare or dotted identifier (without quotes or brackets) after DEFINE FUNCTION.",
        DaxParserDiagnosticCodes.ByExpected => "Add BY after ORDER (ORDER BY <expression>).",
        DaxParserDiagnosticCodes.AtExpected => "Add AT after START (START AT <expression>).",
        DaxParserDiagnosticCodes.LambdaArrowExpected => "Add '=>' between the UDF parameter list and the function body.",
        DaxParserDiagnosticCodes.LeadingEqualsNotPermitted => "Remove the leading '=' or parse with AllowLeadingEquals enabled.",
        _ => "Check the highlighted token and surrounding DAX syntax."
    };
}
