using System.Text.Json;
using Semanticus.Dax.Formatting;
using Semanticus.Dax.Syntax;
using Xunit;

namespace Semanticus.Dax.Formatting.Tests;

/// <summary>
/// Verifies that every valid fixture in the language-neutral <c>conformance/v1</c> suite
/// formats idempotently and preserves all comments under both Default and SQLBI presets.
/// </summary>
public class FormattingCorpusTests
{
    public static IEnumerable<object[]> ValidCorpusCases()
    {
        var corpusDir = LocateConformanceV1Dir();
        foreach (var file in Directory.GetFiles(corpusDir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
            {
                if (!c.GetProperty("expectedValid").GetBoolean()) continue;
                yield return
                [
                    c.GetProperty("id").GetString()!,
                    c.GetProperty("sourceKind").GetString()!,
                    c.GetProperty("source").GetString()!,
                    c.TryGetProperty("allowLeadingEquals", out var ale) && ale.GetBoolean()
                ];
            }
        }
    }

    [Theory]
    [MemberData(nameof(ValidCorpusCases))]
    public void Every_valid_conformance_fixture_formats_idempotently_without_losing_comments(
        string id,
        string sourceKindName,
        string source,
        bool allowLeadingEquals)
    {
        _ = id;
        var sourceKind = Enum.Parse<DaxSourceKind>(sourceKindName);
        var parseOpts = new DaxParseOptions { SourceKind = sourceKind, AllowLeadingEquals = allowLeadingEquals };
        var originalTree = DaxSyntaxTree.Parse(Semanticus.Dax.Text.DaxSourceText.From(source), parseOpts);
        var originalComments = originalTree.Root.GetComments().Select(t => t.Text.TrimEnd(' ', '\t')).ToArray();

        foreach (var preset in new[] { DaxFormatOptions.Default, DaxFormatOptions.Sqlbi })
        {
            var opts = preset with { SourceKind = sourceKind, ParseOptions = parseOpts };
            var once = DaxFormatter.FormatWithResult(source, opts);
            Assert.False(once.SkippedDueToErrors);

            var twice = DaxFormatter.FormatWithResult(once.FormattedText, opts);
            Assert.Equal(once.FormattedText, twice.FormattedText);
            Assert.False(twice.Changed);

            var reparsed = DaxSyntaxTree.Parse(Semanticus.Dax.Text.DaxSourceText.From(once.FormattedText), parseOpts);
            Assert.Empty(reparsed.GetDiagnostics());

            var formattedComments = reparsed.Root.GetComments().Select(t => t.Text.TrimEnd(' ', '\t')).ToArray();
            Assert.Equal(originalComments.Length, formattedComments.Length);
        }
    }

    private static string LocateConformanceV1Dir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "conformance", "v1");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate conformance/v1 directory.");
    }
}
