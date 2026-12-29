using System.Text.Json;
using Semanticus.Dax.Syntax;
using Semanticus.Dax.Text;
using Xunit;

namespace Semanticus.Dax.Tests;

/// <summary>
/// Executes every language-neutral fixture in <c>conformance/v1/*.json</c> against <see cref="DaxSyntaxTree"/>,
/// enforcing 100% lossless round-trip, expected validity/diagnostics, root kinds, and extracted references.
/// </summary>
public class ConformanceCorpusTests
{
    public static IEnumerable<object[]> AllCorpusCases()
    {
        var corpusDir = LocateConformanceV1Dir();
        foreach (var file in Directory.GetFiles(corpusDir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var category = doc.RootElement.GetProperty("category").GetString()!;
            foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
            {
                yield return
                [
                    c.GetProperty("id").GetString()!,
                    category,
                    c.GetRawText()
                ];
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllCorpusCases))]
    public void Conformance_fixture_matches_contract_and_roundtrips_losslessly(string id, string category, string rawJson)
    {
        _ = (id, category);
        using var doc = JsonDocument.Parse(rawJson);
        var c = doc.RootElement;

        var sourceKind = Enum.Parse<DaxSourceKind>(c.GetProperty("sourceKind").GetString()!);
        var source = c.GetProperty("source").GetString()!;
        var allowLeadingEquals = c.TryGetProperty("allowLeadingEquals", out var ale) && ale.GetBoolean();
        var expectedValid = c.GetProperty("expectedValid").GetBoolean();

        var tree = DaxSyntaxTree.Parse(
            DaxSourceText.From(source),
            new DaxParseOptions { SourceKind = sourceKind, AllowLeadingEquals = allowLeadingEquals });

        // Invariant: 100% lossless round-trip on EVERY valid and negative fixture.
        Assert.Equal(source, tree.Root.ToFullString());

        var diagnostics = tree.GetDiagnostics();
        if (expectedValid)
            Assert.Empty(diagnostics);
        else
            Assert.NotEmpty(diagnostics);

        if (c.TryGetProperty("expectedDiagnosticCodes", out var expCodes))
        {
            var actualCodes = diagnostics.Select(d => d.Code).ToHashSet(StringComparer.Ordinal);
            foreach (var code in expCodes.EnumerateArray())
                Assert.Contains(code.GetString()!, actualCodes);
        }

        if (c.TryGetProperty("expectedRootKind", out var expRootKind))
            Assert.Equal(expRootKind.GetString(), tree.Root.Kind.ToString());

        if (c.TryGetProperty("expectedQualifiedReferences", out var expQual))
        {
            var actual = tree.Root.GetQualifiedReferences().Select(q => $"{q.QualifierName}[{q.ObjectName}]").ToArray();
            var expected = expQual.EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.Equal(expected, actual);
        }

        if (c.TryGetProperty("expectedUnqualifiedReferences", out var expUnqual))
        {
            var actual = tree.Root.GetUnqualifiedBracketedReferences().Select(b => b.ValueText).ToArray();
            var expected = expUnqual.EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.Equal(expected, actual);
        }

        if (c.TryGetProperty("expectedFunctions", out var expFns))
        {
            var actual = tree.Root.GetFunctionCalls().Select(f => f.FunctionName).ToArray();
            var expected = expFns.EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.Equal(expected, actual);
        }

        if (c.TryGetProperty("expectedDeclaredVariables", out var expVars))
        {
            var actual = tree.Root.GetDeclaredVariables().Select(v => v.Text).ToArray();
            var expected = expVars.EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.Equal(expected, actual);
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
        throw new DirectoryNotFoundException("Could not locate conformance/v1 directory from test base directory.");
    }
}
