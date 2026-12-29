using System.Text.Json;
using Semanticus.Dax.Analysis;
using Semanticus.Dax.Syntax;
using Semanticus.Dax.Text;
using Xunit;

namespace Semanticus.Dax.Analysis.Tests;

/// <summary>
/// Executes the analysis and safe-refactoring fixtures in <c>conformance/v1/07-analysis-and-refactoring.json</c>.
/// </summary>
public class AnalysisCorpusTests
{
    public static IEnumerable<object[]> AnalysisCorpusCases()
    {
        var file = Path.Combine(LocateConformanceV1Dir(), "07-analysis-and-refactoring.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            yield return [c.GetProperty("id").GetString()!, c.GetRawText()];
        }
    }

    [Theory]
    [MemberData(nameof(AnalysisCorpusCases))]
    public void Analysis_conformance_fixture_matches_scope_and_refactor_contract(string id, string rawJson)
    {
        _ = id;
        using var doc = JsonDocument.Parse(rawJson);
        var c = doc.RootElement;

        var sourceKind = Enum.Parse<DaxSourceKind>(c.GetProperty("sourceKind").GetString()!);
        var source = c.GetProperty("source").GetString()!;
        var tree = DaxSyntaxTree.Parse(DaxSourceText.From(source), new DaxParseOptions { SourceKind = sourceKind });
        var scope = DaxScopeAnalyzer.Analyze(tree);

        if (c.TryGetProperty("expectedUnusedVariables", out var expUnused))
        {
            var actual = scope.UnusedVariables.Select(s => s.Name).ToArray();
            var expected = expUnused.EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.Equal(expected, actual);
        }

        if (c.TryGetProperty("expectedShadowedSymbols", out var expShadowed))
        {
            var actual = scope.ShadowedSymbols.Select(s => s.Name).ToArray();
            var expected = expShadowed.EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.Equal(expected, actual);
        }

        if (c.TryGetProperty("renameCheck", out var rename))
        {
            var kind = rename.GetProperty("kind").GetString()!;
            var edit = kind switch
            {
                "LocalSymbol" => DaxRefactorer.RenameLocalSymbol(
                    tree,
                    rename.GetProperty("offset").GetInt32(),
                    rename.GetProperty("newName").GetString()!),
                "Table" => DaxRefactorer.RenameTable(
                    tree,
                    rename.GetProperty("oldName").GetString()!,
                    rename.GetProperty("newName").GetString()!),
                "QualifiedObject" => DaxRefactorer.RenameQualifiedObject(
                    tree,
                    rename.GetProperty("tableName").GetString()!,
                    rename.GetProperty("oldName").GetString()!,
                    rename.GetProperty("newName").GetString()!),
                "UnqualifiedReference" => DaxRefactorer.RenameUnqualifiedReference(
                    tree,
                    rename.GetProperty("oldName").GetString()!,
                    rename.GetProperty("newName").GetString()!),
                _ => throw new InvalidOperationException($"Unknown rename kind: {kind}")
            };

            if (rename.TryGetProperty("expectedVerified", out var expVer))
                Assert.Equal(expVer.GetBoolean(), edit.Verified);

            Assert.Equal(rename.GetProperty("expectedUpdatedText").GetString(), edit.UpdatedText);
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
