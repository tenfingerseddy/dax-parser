using System.Reflection;
using Semanticus.Dax.Analysis;
using Semanticus.Dax.Syntax;
using Semanticus.Dax.Text;
using Xunit;

namespace Semanticus.Dax.Analysis.Tests;

public class DaxAnalysisTests
{
    [Fact]
    public void Sequential_var_scoping_and_shadowing_bind_to_exact_declarations()
    {
        // Inner VAR x = x + 1 must bind the RHS 'x' to the OUTER x, and inner RETURN x to INNER x,
        // while the trailing '+ x' binds back to OUTER x!
        const string source = "VAR x = 10 RETURN (VAR x = x + 1 RETURN x) + x";
        var tree = DaxSyntaxTree.ParseExpression(source);
        Assert.Empty(tree.GetDiagnostics());

        var analysis = DaxScopeAnalyzer.Analyze(tree);
        Assert.Equal(2, analysis.Symbols.Count);
        var outerX = analysis.Symbols[0];
        var innerX = analysis.Symbols[1];

        Assert.Equal("x", outerX.Name);
        Assert.Equal("x", innerX.Name);
        Assert.Null(outerX.ShadowedSymbol);
        Assert.Same(outerX, innerX.ShadowedSymbol);

        // Outer x is referenced TWICE: in 'VAR x = x + 1' and in trailing '+ x'.
        Assert.Equal(2, outerX.References.Count);
        // Inner x is referenced ONCE: in inner 'RETURN x'.
        Assert.Single(innerX.References);
        Assert.Equal(source.IndexOf("RETURN x)", StringComparison.Ordinal) + 7, innerX.References[0].Span.Start);
    }

    [Fact]
    public void Operand_var_blocks_and_udf_parameters_resolve_cleanly()
    {
        const string operandSource = "VAR v = 3 RETURN v + VAR x = 4 RETURN x + v";
        var opAnalysis = DaxScopeAnalyzer.Analyze(operandSource);
        Assert.Equal(2, opAnalysis.Symbols.Count);
        Assert.Equal(2, opAnalysis.Symbols[0].References.Count); // v used twice
        Assert.Single(opAnalysis.Symbols[1].References);         // x used once

        const string udfSource = "(sales : DECIMAL VAL, cost : DECIMAL VAL = 0, unused : INT64) => VAR m = sales - cost RETURN DIVIDE(m, sales, BLANK())";
        var udfTree = DaxSyntaxTree.ParseUdfBody(udfSource);
        var udfAnalysis = DaxScopeAnalyzer.Analyze(udfTree);
        Assert.Equal(4, udfAnalysis.Symbols.Count);
        Assert.Equal("unused", Assert.Single(udfAnalysis.UnusedParameters).Name);
        Assert.Empty(udfAnalysis.UnusedVariables);
    }

    [Fact]
    public void Query_define_scope_and_dependency_graph_separate_local_and_external_targets()
    {
        const string query = """
            DEFINE
                VAR TargetYear = 2026
                FUNCTION Demo.Scale = (x : DECIMAL VAL) => x * 10
                MEASURE 'Sales'[Net] = CALCULATE(SUM('Sales'[Amount]), 'Date'[Year] = TargetYear, 'Fact'[OrderDate].[Date] <> BLANK())
                MEASURE 'Sales'[Scaled] = Demo.Scale([Net]) + [ExternalMeasure]
            EVALUATE
                ROW("Scaled", [Scaled])
            """;

        var tree = DaxSyntaxTree.ParseQuery(query);
        Assert.Empty(tree.GetDiagnostics());

        var analysis = DaxScopeAnalyzer.Analyze(tree);
        var graph = analysis.DependencyGraph;

        // Local query measure [Net], [Scaled], and local UDF Demo.Scale resolve locally and are NOT external.
        Assert.DoesNotContain("Demo.Scale", graph.ExternalFunctions);
        Assert.Contains("CALCULATE", graph.ExternalFunctions);
        Assert.Contains("SUM", graph.ExternalFunctions);

        Assert.DoesNotContain("Net", graph.ExternalUnqualifiedReferences);
        Assert.DoesNotContain("Scaled", graph.ExternalUnqualifiedReferences);
        Assert.DoesNotContain("Date", graph.ExternalUnqualifiedReferences); // variation suffix excluded
        Assert.Equal(["ExternalMeasure"], graph.ExternalUnqualifiedReferences);

        Assert.Contains("Sales", graph.ExternalTables);
        Assert.Contains("Date", graph.ExternalTables);
        Assert.Contains("Fact", graph.ExternalTables);
    }

    [Fact]
    public void Rename_local_symbol_respects_shadowing_preserves_comments_and_rejects_capture()
    {
        const string source = "VAR x /* outer */ = 1 RETURN (VAR x = 2 RETURN x) + x";
        var tree = DaxSyntaxTree.ParseExpression(source);

        // Rename outer x (at offset 4) -> outerVal; inner x stays untouched!
        var outerRename = DaxRefactorer.RenameLocalSymbol(tree, 4, "outerVal");
        Assert.True(outerRename.Changed);
        Assert.True(outerRename.Verified);
        Assert.Empty(outerRename.NewDiagnostics);
        Assert.Equal("VAR outerVal /* outer */ = 1 RETURN (VAR x = 2 RETURN x) + outerVal", outerRename.UpdatedText);

        // Rename inner x (at offset 34) -> innerVal; outer x stays untouched!
        var innerRename = DaxRefactorer.RenameLocalSymbol(tree, 34, "innerVal");
        Assert.True(innerRename.Changed);
        Assert.True(innerRename.Verified);
        Assert.Equal("VAR x /* outer */ = 1 RETURN (VAR innerVal = 2 RETURN innerVal) + x", innerRename.UpdatedText);

        // Reject reserved keyword and capture collisions safely.
        var badKeyword = DaxRefactorer.RenameLocalSymbol(tree, 4, "RETURN");
        Assert.False(badKeyword.Verified);
        Assert.False(badKeyword.Changed);
        Assert.NotNull(badKeyword.SkippedReason);

        const string captureCase = "VAR a = 1 RETURN (VAR b = 2 RETURN a + b)";
        var captureTree = DaxSyntaxTree.ParseExpression(captureCase);
        var captured = DaxRefactorer.RenameLocalSymbol(captureTree, 4, "b");
        Assert.False(captured.Verified);
        Assert.Contains("captured", captured.SkippedReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rename_table_and_qualified_object_handle_quoting_variations_and_local_vars()
    {
        const string source = "VAR Sales = 10 RETURN SUM('Sales'[Amount]) + CALCULATE(COUNTROWS(Sales), 'Sales'[OrderDate].[Date] <> BLANK()) + Sales";
        var tree = DaxSyntaxTree.ParseExpression(source);

        // Notice: bare 'Sales' is bound to local VAR Sales, so RenameTable only renames qualified 'Sales'[...]
        // (and NOT local VAR Sales or its bare references!), auto-quoting 'Fact O''Brien'.
        var tableRename = DaxRefactorer.RenameTable(tree, "Sales", "Fact O'Brien");
        Assert.True(tableRename.Changed);
        Assert.True(tableRename.Verified);
        Assert.Equal(
            "VAR Sales = 10 RETURN SUM('Fact O''Brien'[Amount]) + CALCULATE(COUNTROWS(Sales), 'Fact O''Brien'[OrderDate].[Date] <> BLANK()) + Sales",
            tableRename.UpdatedText);

        // Rename qualified column while preserving variation suffix .[Date] and auto-escaping ']'.
        var colRename = DaxRefactorer.RenameQualifiedObject(tree, "Sales", "OrderDate", "Order [Date]");
        Assert.True(colRename.Changed);
        Assert.True(colRename.Verified);
        Assert.Contains("'Sales'[Order [Date]]].[Date]", colRename.UpdatedText);

        // Rename unqualified measure without touching qualified 'Sales'[Amount] or variation .[Date].
        var measureTree = DaxSyntaxTree.ParseExpression("DIVIDE([Total], 'Sales'[Total]) + 'Fact'[OrderDate].[Total]");
        var measureRename = DaxRefactorer.RenameUnqualifiedReference(measureTree, "Total", "Net Total");
        Assert.True(measureRename.Verified);
        Assert.Equal("DIVIDE([Net Total], 'Sales'[Total]) + 'Fact'[OrderDate].[Total]", measureRename.UpdatedText);
    }

    [Fact]
    public void Apply_verified_edits_catches_syntax_breaking_changes()
    {
        var tree = DaxSyntaxTree.ParseExpression("SUM('Sales'[Amount])");
        var broken = DaxRefactorer.ApplyVerifiedEdits(tree, [new TextChange(new TextSpan(19, 1), "")]);
        Assert.True(broken.Changed);
        Assert.False(broken.Verified);
        Assert.NotEmpty(broken.NewDiagnostics);
        Assert.NotNull(broken.SkippedReason);
    }

    [Fact]
    public void Editor_context_resolves_active_argument_index_in_scope_symbols_and_trivia()
    {
        const string source = """
            // comment line
            VAR a = 1
            VAR b = 2
            RETURN
                DIVIDE(a, b, "fallback")
            """;

        var tree = DaxSyntaxTree.ParseExpression(source);

        // Cursor on 'b' inside DIVIDE(a, b, "fallback") -> arg index 1, both a and b in scope.
        var bOffset = source.IndexOf(", b,", StringComparison.Ordinal) + 2;
        var ctx = DaxEditorContext.AtOffset(tree, bOffset);
        Assert.NotNull(ctx.EnclosingCall);
        Assert.Equal("DIVIDE", ctx.EnclosingCall!.FunctionName);
        Assert.Equal(1, ctx.ActiveArgumentIndex);
        Assert.Equal("b", ctx.SymbolAtCursor?.Name);
        Assert.Equal(["a", "b"], ctx.InScopeSymbols.Select(s => s.Name).ToArray());
        Assert.False(ctx.IsInsideComment);
        Assert.False(ctx.IsInsideStringLiteral);

        // Cursor inside comment and inside string literal.
        var commentCtx = DaxEditorContext.AtOffset(tree, 5);
        Assert.True(commentCtx.IsInsideComment);

        var strOffset = source.IndexOf("fallback", StringComparison.Ordinal) + 2;
        var strCtx = DaxEditorContext.AtOffset(tree, strOffset);
        Assert.True(strCtx.IsInsideStringLiteral);
        Assert.Equal(2, strCtx.ActiveArgumentIndex);
    }

    [Fact]
    public void Diagnostic_explainer_renders_line_column_caret_excerpt_and_suggestion()
    {
        const string badQuery = "DEFINE MEASURE bad = 1\nEVALUATE { 1 }";
        var tree = DaxSyntaxTree.ParseQuery(badQuery);
        var explanations = DaxDiagnosticExplainer.ExplainAll(tree);
        var exp = Assert.Single(explanations);

        Assert.Equal(DaxParserDiagnosticCodes.QualifiedDefinitionNameExpected, exp.Diagnostic.Code);
        Assert.Equal(1, exp.Line);
        Assert.Equal(16, exp.Column);
        Assert.Contains("DEFINE MEASURE bad = 1", exp.FormattedExcerpt);
        Assert.Contains("^^^", exp.FormattedExcerpt);
        Assert.Contains("table name", exp.Suggestion, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Lint_analyzer_flags_unused_shadowed_duplicate_and_iferror_with_zero_false_positives()
    {
        const string messy = """
            VAR unused = 1
            VAR dup = 2
            VAR dup = 3
            RETURN
                IFERROR((VAR dup = 4 RETURN dup), 0)
            """;

        var tree = DaxSyntaxTree.ParseExpression(messy);
        var issues = DaxLintAnalyzer.Analyze(tree);

        Assert.Contains(issues, i => i.Code == DaxLintAnalyzer.UnusedVariableCode && i.Message.Contains("unused"));
        Assert.Contains(issues, i => i.Code == DaxLintAnalyzer.DuplicateSymbolCode && i.Message.Contains("dup"));
        Assert.Contains(issues, i => i.Code == DaxLintAnalyzer.ShadowedSymbolCode && i.Message.Contains("dup"));
        Assert.Contains(issues, i => i.Code == DaxLintAnalyzer.IfErrorUsageCode);

        // Clean DAX produces zero lint issues.
        var clean = DaxSyntaxTree.ParseExpression("VAR total = SUM('Sales'[Amount]) RETURN DIVIDE(total, 100, 0)");
        Assert.Empty(DaxLintAnalyzer.Analyze(clean));
    }

    [Fact]
    public void Deep_binary_chain_analyzes_without_stack_overflow_and_declares_aot_metadata()
    {
        var deep = "VAR x = 1 RETURN " + string.Join(" + ", Enumerable.Repeat("x", 2_000));
        var tree = DaxSyntaxTree.ParseExpression(deep);
        var analysis = DaxScopeAnalyzer.Analyze(tree);
        Assert.Equal(2_000, Assert.Single(analysis.Symbols).References.Count);

        var metadata = typeof(DaxScopeAnalyzer).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .ToDictionary(a => a.Key, a => a.Value);
        Assert.Equal("True", metadata["IsTrimmable"]);
        Assert.Equal("True", metadata["IsAotCompatible"]);
    }

    [Fact]
    public void Rename_from_reference_query_var_collision_and_define_table_work_cleanly()
    {
        // Rename DEFINE VAR from a reference inside EVALUATE.
        const string query = """
            DEFINE
                VAR Rate = 0.1
                TABLE 'Sales' = { (1) }
                MEASURE 'Sales'[Tax] = SUM(Sales[Amount]) * Rate
            EVALUATE
                FILTER(Sales, [Tax] > Rate)
            """;

        var tree = DaxSyntaxTree.ParseQuery(query);
        var rateRefOffset = query.LastIndexOf("Rate", StringComparison.Ordinal) + 1;
        var renamedVar = DaxRefactorer.RenameLocalSymbol(tree, rateRefOffset, "TaxRate");
        Assert.True(renamedVar.Verified);
        Assert.Contains("VAR TaxRate = 0.1", renamedVar.UpdatedText);
        Assert.Contains("* TaxRate", renamedVar.UpdatedText);
        Assert.Contains("> TaxRate)", renamedVar.UpdatedText);

        // RenameTable updates DEFINE TABLE, DEFINE MEASURE qualifier, Sales[Amount], and bare FILTER(Sales, ...).
        var renamedTable = DaxRefactorer.RenameTable(tree, "Sales", "Fact Sales");
        Assert.True(renamedTable.Verified);
        Assert.Contains("TABLE 'Fact Sales' = { (1) }", renamedTable.UpdatedText);
        Assert.Contains("MEASURE 'Fact Sales'[Tax] = SUM('Fact Sales'[Amount]) * Rate", renamedTable.UpdatedText);
        Assert.Contains("FILTER('Fact Sales', [Tax] > Rate)", renamedTable.UpdatedText);

        // Sibling collision in same VAR block is rejected cleanly.
        var dupTree = DaxSyntaxTree.ParseExpression("VAR a = 1 VAR b = 2 RETURN a + b");
        var collision = DaxRefactorer.RenameLocalSymbol(dupTree, 4, "b");
        Assert.False(collision.Verified);
        Assert.False(collision.Changed);
        Assert.Contains("already declares", collision.SkippedReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Nested_call_editor_context_and_multiline_diagnostic_excerpts_report_exact_positions()
    {
        const string expr = "CALCULATE(SUM('Sales'[Amount]), 'Date'[Year] = 2026)";
        var tree = DaxSyntaxTree.ParseExpression(expr);

        var innerOffset = expr.IndexOf("'Sales'", StringComparison.Ordinal) + 2;
        var innerCtx = DaxEditorContext.AtOffset(tree, innerOffset);
        Assert.Equal("SUM", innerCtx.EnclosingCall?.FunctionName);
        Assert.Equal(0, innerCtx.ActiveArgumentIndex);

        var outerArg1Offset = expr.IndexOf("'Date'", StringComparison.Ordinal) + 2;
        var outerCtx = DaxEditorContext.AtOffset(tree, outerArg1Offset);
        Assert.Equal("CALCULATE", outerCtx.EnclosingCall?.FunctionName);
        Assert.Equal(1, outerCtx.ActiveArgumentIndex);

        const string multiLineBroken = "VAR x = 1\nVAR y = 2\nRETURN\n    SUM('Sales'[Amount] + )";
        var brokenTree = DaxSyntaxTree.ParseExpression(multiLineBroken);
        var explanations = DaxDiagnosticExplainer.ExplainAll(brokenTree);
        Assert.NotEmpty(explanations);
        Assert.All(explanations, e =>
        {
            Assert.Equal(4, e.Line);
            Assert.Contains("4 |     SUM('Sales'[Amount] + )", e.FormattedExcerpt);
            Assert.False(string.IsNullOrWhiteSpace(e.Suggestion));
        });
    }
}
