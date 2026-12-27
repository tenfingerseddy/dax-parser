using System.Reflection;
using Semanticus.Dax.Formatting;
using Semanticus.Dax.Syntax;
using Semanticus.Dax.Text;
using Xunit;

namespace Semanticus.Dax.Formatting.Tests;

public class DaxFormatterTests
{
    public static IEnumerable<object[]> RealWorldCorpus()
    {
        yield return ["SUM('Sales'[Amount])"];
        yield return ["= RUNNINGSUM([Sales], ROWS)"];
        yield return ["VAR x=SUM('Sales'[Amount]) VAR y=CALCULATE([Sales],'Date'[Year]=2026) RETURN DIVIDE(x-y,y,BLANK())"];
        yield return ["SWITCH(TRUE(),'Sales'[Amount]>1000,\"High\",'Sales'[Amount]>100,\"Medium\",\"Low\")"];
        yield return ["CALCULATE(SUM('Sales'[Amount]),'Date'[Year]=2026,'Product'[Active]=TRUE(),ALL('Region'))"];
        yield return ["TOTALYTD(SUM('Sales'[Amount]),'Fact'[EstimatedCloseDate].[Date])"];
        yield return ["3 * VAR x = 4 RETURN x + 1"];
        yield return ["VAR v = 3 RETURN v + VAR x = 4 RETURN x"];
        yield return ["NOT ISBLANK('Sales'[Amount]) && 'Date'[Year] IN { 2024, 2025, 2026 }"];
        yield return ["{ (1, \"A\"), (2, \"B\"), (3, \"C\") }"];
        yield return ["F(1, , 3)"];
        yield return ["F(1,)"];
        yield return ["BLANK()"];
        yield return ["(sales : DECIMAL VAL, cost : DECIMAL VAL = 0) => DIVIDE(sales - cost, sales, BLANK())"];
        yield return ["/// Computes net margin.\n/// @param {DECIMAL} sales - Gross sales.\n/// @returns Margin ratio.\n(sales : DECIMAL VAL, cost : DECIMAL VAL = 0) => VAR margin = sales - cost RETURN DIVIDE(margin, sales, BLANK())"];
        yield return ["(cal : CALENDARREF, col : COLUMNREF, m : MEASUREREF) => TOTALWTD(m, cal) + CALCULATE(m, TABLEOF(col))"];
        yield return ["MEASURE 'Sales'[Total] = SUM('Sales'[Amount])"];
        yield return ["DEFINE MEASURE 'Sales'[Total]=SUM('Sales'[Amount]) FORMAT_STRING=\"$#,0.00\" VAR TargetYear=2026 FUNCTION Demo.Scale=(x:DECIMAL VAL=1)=>x*10 EVALUATE SUMMARIZECOLUMNS('Date'[Year],\"Total\",[Total]) ORDER BY 'Date'[Year] DESC START AT 2025"];
        yield return ["""
            DEFINE
                MEASURE 'Sales'[Total] = SUM('Sales'[Amount])
            WITH VISUAL SHAPE
                AXIS ROWS
                    GROUP 'Date'[Year]
                    TOTAL 'Date'[Year]
                    ORDER BY 'Date'[Year] ASC
                    BLANKS FIRST
                DENSIFY "IsTotal"
            EVALUATE
                SUMMARIZECOLUMNS('Date'[Year], "Total", [Total])
            """];
        yield return ["EVALUATE INFO.VIEW.MEASURES()"];
        yield return ["WINDOW(-2, REL, 0, REL, SUMMARIZE(ALLSELECTED('Sales'), 'Date'[Year], 'Date'[Month]), ORDERBY('Date'[Year], ASC, 'Date'[Month], ASC), KEEP, PARTITIONBY('Date'[Year]), MATCHBY('Date'[Month]))"];
    }

    [Theory]
    [MemberData(nameof(RealWorldCorpus))]
    public void Formatting_preserves_tokens_and_is_idempotent_across_presets(string source)
    {
        var presets = new[]
        {
            DaxFormatOptions.Default,
            DaxFormatOptions.Sqlbi,
            DaxFormatOptions.Default with { LeadingCommas = true },
            DaxFormatOptions.Default with { UseTabs = true, MaxLineLength = 60 },
            DaxFormatOptions.Default with { KeywordCasing = DaxKeywordCasing.Preserve }
        };

        var kind = DaxFormatter.DetectSourceKind(source);
        var parseOpts = new DaxParseOptions { SourceKind = kind, AllowLeadingEquals = source.TrimStart().StartsWith('=') };
        var originalTree = DaxSyntaxTree.Parse(DaxSourceText.From(source), parseOpts);
        Assert.Empty(originalTree.GetDiagnostics());

        foreach (var opts in presets)
        {
            var r1 = DaxFormatter.FormatWithResult(source, opts);
            Assert.False(r1.SkippedDueToErrors);
            Assert.Empty(r1.Diagnostics);

            // Minimal TextChange reproduces FormattedText identically.
            var patched = DaxSourceText.From(source).WithChanges(r1.MinimalChange).ToString();
            Assert.Equal(r1.FormattedText, patched);

            // Idempotency: Format(Format(x)) == Format(x).
            var r2 = DaxFormatter.FormatWithResult(r1.FormattedText, opts);
            Assert.Equal(r1.FormattedText, r2.FormattedText);
            Assert.False(r2.Changed);

            // Semantic token preservation: formatted text reparses with zero diagnostics and identical non-trivia tokens.
            var formattedTree = DaxSyntaxTree.Parse(DaxSourceText.From(r1.FormattedText), parseOpts);
            Assert.Empty(formattedTree.GetDiagnostics());

            if (opts.KeywordCasing == DaxKeywordCasing.Preserve)
            {
                Assert.True(originalTree.Root.IsEquivalentTo(formattedTree.Root, ignoreTrivia: true));
            }
            else
            {
                var origTokens = originalTree.Root.DescendantTokens().Where(t => t.Kind != SyntaxKind.EndOfFileToken).ToArray();
                var fmtTokens = formattedTree.Root.DescendantTokens().Where(t => t.Kind != SyntaxKind.EndOfFileToken).ToArray();
                Assert.Equal(origTokens.Length, fmtTokens.Length);
                for (var i = 0; i < origTokens.Length; i++)
                {
                    Assert.Equal(origTokens[i].Kind, fmtTokens[i].Kind);
                    if (DaxSyntaxFacts.IsKeyword(origTokens[i].Kind))
                        Assert.Equal(origTokens[i].Text, fmtTokens[i].Text, StringComparer.OrdinalIgnoreCase);
                    else
                        Assert.Equal(origTokens[i].Text, fmtTokens[i].Text);
                }
            }
        }
    }

    [Fact]
    public void Default_and_sqlbi_presets_format_var_and_calculate_idiomatically()
    {
        const string messy = "var x=SUM('Sales'[Amount]) return CALCULATE(x,'Date'[Year]=2026,'Product'[Active]=TRUE())";

        var defaultOut = DaxFormatter.Format(messy, DaxFormatOptions.Default);
        Assert.Equal(
            """
            VAR x = SUM('Sales'[Amount])
            RETURN
                CALCULATE(
                    x,
                    'Date'[Year] = 2026,
                    'Product'[Active] = TRUE()
                )
            """.Replace("\r\n", "\n"),
            defaultOut);

        var sqlbiOut = DaxFormatter.Format(messy, DaxFormatOptions.Sqlbi);
        Assert.Equal(
            """
            VAR x = SUM ( 'Sales'[Amount] )
            RETURN
                CALCULATE (
                    x,
                    'Date'[Year] = 2026,
                    'Product'[Active] = TRUE ()
                )
            """.Replace("\r\n", "\n"),
            sqlbiOut);
    }

    [Fact]
    public void All_comment_kinds_are_preserved_in_order_and_remain_idempotent()
    {
        const string source = """
            // Leading measure comment
            VAR x = /* inline block */ SUM('Sales'[Amount]) // trailing after SUM
            -- Second var comment
            VAR y = CALCULATE(
                x, // keep x
                /* year filter */ 'Date'[Year] = 2026
            )
            RETURN
                DIVIDE(x, y, 0)
            // Trailing EOF comment
            """;

        var expectedComments = new[]
        {
            "// Leading measure comment",
            "/* inline block */",
            "// trailing after SUM",
            "-- Second var comment",
            "// keep x",
            "/* year filter */",
            "// Trailing EOF comment"
        };

        var formatted = DaxFormatter.Format(source);
        var lastIndex = -1;
        foreach (var comment in expectedComments)
        {
            var idx = formatted.IndexOf(comment, StringComparison.Ordinal);
            Assert.True(idx > lastIndex, $"Expected comment '{comment}' in order in:\n{formatted}");
            lastIndex = idx;
        }

        // Re-parses cleanly with zero errors and exact idempotency.
        var tree = DaxSyntaxTree.ParseExpression(formatted);
        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(formatted, DaxFormatter.Format(formatted));
    }

    [Fact]
    public void Doc_comments_above_udf_and_query_function_are_preserved_cleanly()
    {
        const string udf = """
            /// Computes net margin safely.
            /// @param {DECIMAL} sales - Net sales.
            /// @param {DECIMAL} cost - Cost of goods.
            /// @returns Ratio between 0 and 1.
            (sales:DECIMAL VAL,cost:DECIMAL VAL=0)=>VAR m=sales-cost RETURN DIVIDE(m,sales,BLANK())
            """;

        var formatted = DaxFormatter.Format(udf);
        var tree = DaxSyntaxTree.ParseUdfBody(formatted);
        Assert.Empty(tree.GetDiagnostics());

        var doc = tree.Root.GetDocumentationComment();
        Assert.NotNull(doc);
        Assert.Equal("Computes net margin safely.", doc!.Summary);
        Assert.Equal(2, doc.Parameters.Count);
        Assert.Equal("Ratio between 0 and 1.", doc.Returns);
        Assert.Equal(formatted, DaxFormatter.Format(formatted));
    }

    [Fact]
    public void Syntax_errors_are_skipped_by_default_and_preserved_safely_when_forced()
    {
        const string broken = "SUM('Sales'[Amount] + )";

        var safe = DaxFormatter.FormatWithResult(broken);
        Assert.True(safe.SkippedDueToErrors);
        Assert.False(safe.Changed);
        Assert.Equal(broken, safe.FormattedText);
        Assert.NotEmpty(safe.Diagnostics);

        var forced = DaxFormatter.FormatWithResult(broken, DaxFormatOptions.Default with { FormatOnSyntaxError = true });
        Assert.False(forced.SkippedDueToErrors);
        Assert.Contains("'Sales'[Amount]", forced.FormattedText);
        Assert.NotEmpty(forced.Diagnostics);
    }

    [Fact]
    public void Leading_commas_crlf_and_keyword_casing_options_work_cleanly()
    {
        const string src = "var a=CALCULATE(SUM('Sales'[Amount]),'Date'[Year]=2026,'Product'[Active]=TRUE()) return a";
        var opts = DaxFormatOptions.Default with
        {
            LeadingCommas = true,
            NewLine = "\r\n",
            KeywordCasing = DaxKeywordCasing.Lowercase
        };

        var formatted = DaxFormatter.Format(src, opts);
        Assert.Contains("\r\n", formatted);
        Assert.Contains("\r\n        , 'Date'[Year] = 2026", formatted);
        Assert.StartsWith("var a =", formatted, StringComparison.Ordinal);
        Assert.Contains("\r\nreturn\r\n", formatted);
        Assert.Equal(formatted, DaxFormatter.Format(formatted, opts));
    }

    [Fact]
    public void Deep_binary_chain_formats_without_stack_overflow()
    {
        var source = string.Join(" + ", Enumerable.Range(1, 2_000));
        var formatted = DaxFormatter.Format(source);
        var reparsed = DaxSyntaxTree.ParseExpression(formatted);
        Assert.Empty(reparsed.GetDiagnostics());
        Assert.Equal(formatted, DaxFormatter.Format(formatted));
    }

    [Fact]
    public void Detect_source_kind_identifies_all_major_dax_forms()
    {
        Assert.Equal(DaxSourceKind.Expression, DaxFormatter.DetectSourceKind("SUM('Sales'[Amount])"));
        Assert.Equal(DaxSourceKind.Expression, DaxFormatter.DetectSourceKind("= RUNNINGSUM([Sales], ROWS)"));
        Assert.Equal(DaxSourceKind.Query, DaxFormatter.DetectSourceKind("// header\nDEFINE MEASURE 'S'[M] = 1 EVALUATE { [M] }"));
        Assert.Equal(DaxSourceKind.Query, DaxFormatter.DetectSourceKind("EVALUATE INFO.VIEW.MEASURES()"));
        Assert.Equal(DaxSourceKind.UdfBody, DaxFormatter.DetectSourceKind("/// doc\n(x : INT64 VAL) => x + 1"));
        Assert.Equal(DaxSourceKind.FormulaDefinition, DaxFormatter.DetectSourceKind("MEASURE 'Sales'[Total] = SUM('Sales'[Amount])"));
        Assert.Equal(DaxSourceKind.Expression, DaxFormatter.DetectSourceKind("TABLE(1)"));
    }

    [Fact]
    public void Formatting_assembly_declares_aot_and_trimming_metadata_and_validates_options()
    {
        var metadata = typeof(DaxFormatter).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .ToDictionary(a => a.Key, a => a.Value);

        Assert.Equal("True", metadata["IsTrimmable"]);
        Assert.Equal("True", metadata["IsAotCompatible"]);

        Assert.Throws<ArgumentNullException>(() => DaxFormatter.Format((string)null!));
        Assert.Throws<ArgumentNullException>(() => DaxFormatter.Format((DaxSyntaxTree)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => DaxFormatter.Format("1", new DaxFormatOptions { IndentSize = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DaxFormatter.Format("1", new DaxFormatOptions { MaxLineLength = 10 }));
        Assert.Throws<ArgumentException>(() => DaxFormatter.Format("1", new DaxFormatOptions { NewLine = "" }));
    }

    [Fact]
    public void Edge_cases_convenience_overloads_and_preparsed_trees_format_cleanly()
    {
        // Empty and whitespace-only inputs are preserved unchanged.
        Assert.Equal("", DaxFormatter.Format(""));
        Assert.Equal("   \n  ", DaxFormatter.Format("   \n  "));

        // Convenience overloads and pre-parsed DaxSyntaxTree overload.
        var exprTree = DaxSyntaxTree.ParseExpression("1+2*3");
        Assert.Equal("1 + 2 * 3", DaxFormatter.Format(exprTree));
        Assert.Equal("1 + 2 * 3", DaxFormatter.FormatExpression("1+2*3"));
        Assert.Equal("= RUNNINGSUM([Sales], ROWS)", DaxFormatter.FormatVisualCalculation("=RUNNINGSUM([Sales],ROWS)"));
        Assert.Equal("(x : INT64 VAL) => x + 1", DaxFormatter.FormatUdfBody("(x:INT64 VAL)=>x+1"));
        Assert.Equal("MEASURE 'Sales'[Total] = SUM('Sales'[Amount])", DaxFormatter.FormatFormulaDefinition("measure 'Sales'[Total]=SUM('Sales'[Amount])"));

        // Multiple EVALUATE statements and multiline block comment preserve exact tokens & comments.
        const string multiQuery = """
            /* Header block
               second line */
            EVALUATE { 1, 2 }
            EVALUATE ROW("X", 42)
            """;
        var formattedQuery = DaxFormatter.FormatQuery(multiQuery);
        Assert.Contains("/* Header block\n   second line */", formattedQuery);
        Assert.Equal(formattedQuery, DaxFormatter.FormatQuery(formattedQuery));
        Assert.Empty(DaxSyntaxTree.ParseQuery(formattedQuery).GetDiagnostics());
    }
}
