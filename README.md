# DAX Parser

[![NuGet](https://img.shields.io/nuget/v/Semanticus.Dax.svg)](https://www.nuget.org/packages/Semanticus.Dax)

A standalone, zero-dependency C# DAX lexer and full-fidelity syntax parser for .NET 8 and .NET 10.

It parses DAX expressions, user-defined functions (UDFs), and full DAX queries into a lossless red/green syntax tree. Every comment, space, and token stays in the tree, so `tree.Root.ToFullString()` always matches the original source text even on invalid DAX.

## Install

```bash
dotnet add package Semanticus.Dax
```

Packages (`Semanticus.Dax.*.nupkg` and `.snupkg` symbols) are also attached to every [GitHub Release](https://github.com/tenfingerseddy/dax-parser/releases).

## 2-minute quickstart

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download) to build and run the sample (the library package targets both `net8.0` and `net10.0`).

1. Clone this repository and run the quickstart sample:

```bash
dotnet run --project samples/Quickstart
```

2. Use `DaxSyntaxTree` in your own C# code:

```csharp
using Semanticus.Dax.Syntax;

const string dax = """
    // Gross margin % with safe divide
    VAR NetSales = SUM('Sales'[Amount])
    VAR TotalCost = SUM('Sales'[Cost])
    RETURN
        DIVIDE(NetSales - TotalCost, NetSales, BLANK())
    """;

var tree = DaxSyntaxTree.ParseExpression(dax);

// Always lossless, even on broken DAX
Console.WriteLine(tree.Root.ToFullString() == dax); // True

// Inspect diagnostics with exact spans
foreach (var diag in tree.GetDiagnostics())
{
    Console.WriteLine($"{diag.Code} at {diag.Span}: {diag.Message}");
}

// Query the syntax tree without recursion
var functions = tree.Root
    .DescendantNodes()
    .OfType<CallExpressionSyntax>()
    .Select(c => c.Name.ToString().Trim())
    .Distinct(StringComparer.OrdinalIgnoreCase);

Console.WriteLine(string.Join(", ", functions));
```

## What is included

- **Zero runtime dependencies:** Pure .NET BCL only (`net8.0` and `net10.0`). No TOM, ANTLR, or Power BI client libraries required.
- **AOT, trimming, and Python/Spark FFI:** Both target assemblies declare `IsAotCompatible=True` and `IsTrimmable=True`. CI publishes a .NET 10 Linux x64 Native AOT executable and shared libraries (`NativeLib=Shared`) with zero trim or AOT warnings, verified directly from Python via `ctypes`. See [samples/NativeAotFfi](samples/NativeAotFfi/README.md) for a ready-to-run C-ABI + Python sample.
- **Stable v1.x public API:** All 105 public types carry XML documentation and are guarded by an automated public API snapshot test (`PublicApiTests`) across `.NET 8` and `.NET 10`.
- **Full DAX grammar:** Expressions, `VAR`/`RETURN` blocks (including operator operands), table and row constructors, UDFs (with parameter type hints and defaults), and complete DAX queries (`DEFINE`, `MEASURE`, `COLUMN`, `TABLE`, `VAR`, `FUNCTION`, `MPARAMETER`, `ENTITY`, definition annotations, `EVALUATE`, `WITH VISUAL SHAPE`, `ORDER BY`, `START AT`).
- **Roslyn-style API:** Immutable red/green tree with zero-allocation syntax/trivia list enumerators, pooled stack-safe `DescendantNodes`/`DescendantTokens`, `Ancestors`, `FirstAncestorOrSelf<T>`, `FindToken`, `FindNode`, `GetNextToken`, `GetPreviousToken`, `ReplaceNode`/`ReplaceToken`, `IsEquivalentTo`, `WithTriviaFrom`, `NormalizeLineEndings`, `TextChange`/`WithChanges`, `DaxDocComment` (`GetDocumentationComment`), `SyntaxTrivia` factories, `DaxSyntaxFacts` quoting helpers, `DaxSyntaxVisitor`, `DaxSyntaxWalker`, and `DaxSyntaxRewriter`.
- **Safe on huge inputs:** Configurable nesting depth, cancellation tokens, iterative `DescendantNodes`/`DescendantTokens`/`DescendantTrivia`/`FindToken` walks tested up to 200,000-term generated chains, and stack-safe `GetNextToken`/`GetPreviousToken`, `ReplaceNode`/`ReplaceToken`, `DaxSyntaxVisitor`, `DaxSyntaxWalker`, and `DaxSyntaxRewriter` tested up to 50,000 terms.

## Cookbook examples

### Check query definition names

`DaxSyntaxTree.ParseQuery` requires `T[Name]` or `'T'[Name]` for `DEFINE MEASURE` and `DEFINE COLUMN` (`DAXP1207`). `TABLE` accepts bare or single-quoted names (`DAXP1208`), and `FUNCTION` accepts bare or dotted names (`DAXP1209`). These checks do not look up tables or apply to standalone formulas or expression references.

### Flag `IFERROR` calls with exact line numbers

```csharp
var tree = DaxSyntaxTree.ParseExpression("IFERROR(SUM('Sales'[Amount]) / SUM('Sales'[Qty]), 0)");
foreach (var call in tree.Root.GetFunctionCalls("IFERROR"))
{
    var line = tree.GetLinePosition(call.Span.Start).Line + 1;
    Console.WriteLine($"Line {line}: prefer DIVIDE() or explicit checks over IFERROR.");
}
```

### Extract column and measure references

```csharp
var tree = DaxSyntaxTree.ParseExpression("DIVIDE([Net Sales] - SUM('Sales'[Cost]), [Net Sales])");
var columns = tree.Root.GetQualifiedReferences().Select(q => $"{q.QualifierName}[{q.ObjectName}]");
var measures = tree.Root.GetUnqualifiedBracketedReferences().Select(b => b.ValueText).Distinct();
```

For `'Fact'[EstimatedCloseDate].[Date]`, `GetQualifiedReferences()` returns the base column.
Its parent is a `VariationExpressionSyntax` with `Column`, `DotToken`, and `Variation` children.
`Variation.ValueText` is `Date`, not a separate measure reference.

### Find the enclosing function call at a cursor offset

```csharp
var source = "CALCULATE(SUM('Sales'[Amount]), 'Date'[Year] = 2026)";
var tree = DaxSyntaxTree.ParseExpression(source);
var cursor = source.IndexOf("[Amount]", StringComparison.Ordinal) + 1;

var token = tree.Root.FindToken(cursor);
var enclosingCall = token.Parent?.FirstAncestorOrSelf<CallExpressionSyntax>();
Console.WriteLine(enclosingCall?.Name); // SUM
```

### Read `///` documentation comments on a DAX UDF

```csharp
const string udf = """
    /// Computes net margin percentage safely.
    /// @param {DECIMAL} sales - Total net sales.
    /// @param {DECIMAL} cost - Total cost of goods.
    /// @returns Safe ratio between 0 and 1.
    (sales : DECIMAL VAL, cost : DECIMAL VAL) => DIVIDE(sales - cost, sales, BLANK())
    """;

var tree = DaxSyntaxTree.ParseUdfBody(udf);
var doc = tree.Root.GetDocumentationComment();
Console.WriteLine(doc?.Summary); // Computes net margin percentage safely.
```

## Offline DAX formatter (`Semanticus.Dax.Formatting` + `daxfmt`)

Format DAX expressions, queries, UDFs, and visual calculations completely offline with zero cloud API calls, 100% comment preservation, and sub-millisecond speed.

```bash
dotnet add package Semanticus.Dax.Formatting
```

```csharp
using Semanticus.Dax.Formatting;

const string messy = "var x=SUM('Sales'[Amount]) return CALCULATE(x,'Date'[Year]=2026,'Product'[Active]=TRUE())";

// Modern Power BI / Fabric DAX Query View style (default)
string formatted = DaxFormatter.Format(messy);

// Classic SQLBI DAX Formatter style
string sqlbi = DaxFormatter.Format(messy, DaxFormatOptions.Sqlbi);

// Minimal TextChange patch + diagnostics for editor and AI-agent integration
DaxFormatResult result = DaxFormatter.FormatWithResult(messy);
```

Build the standalone Native AOT `daxfmt` CLI (single ~1.8 MB native binary, no .NET runtime needed, ~16,000 formats/sec):

```bash
dotnet publish tools/daxfmt/Semanticus.DaxFmt.csproj -c Release -r linux-x64 -p:PublishAot=true -o dist/daxfmt
echo "VAR x=SUM('Sales'[Amount]) RETURN DIVIDE(x,100,0)" | ./dist/daxfmt/daxfmt
./dist/daxfmt/daxfmt --check queries/          # CI check (exits 1 if any .dax file needs formatting)
./dist/daxfmt/daxfmt --write --style sqlbi queries/
```

## Local scope, verified refactoring, and static linting (`Semanticus.Dax.Analysis`)

Analyze `VAR`/UDF/`DEFINE` scopes, extract local dependency graphs, run comment-preserving safe renames with automatic DAX quoting and post-edit verification, inspect editor caret context, explain diagnostics with underlined snippets, and lint DAX without needing a live semantic model or TOM.

```bash
dotnet add package Semanticus.Dax.Analysis
```

```csharp
using Semanticus.Dax.Analysis;
using Semanticus.Dax.Syntax;

var tree = DaxSyntaxTree.ParseExpression("VAR x /* outer */ = 1 RETURN (VAR x = 2 RETURN x) + x");

// 1. Lexical scope and unused/shadowed variable detection
var scope = DaxScopeAnalyzer.Analyze(tree);
var lintIssues = DaxLintAnalyzer.Analyze(tree, scope);

// 2. Scope-aware, comment-preserving rename (re-parses to confirm zero new syntax errors)
var rename = DaxRefactorer.RenameLocalSymbol(tree, offset: 4, newName: "outerVal");
// rename.Verified == true
// rename.UpdatedText == "VAR outerVal /* outer */ = 1 RETURN (VAR x = 2 RETURN x) + outerVal"

// 3. Safe table/column rename with automatic quoting and variation preservation
var salesTree = DaxSyntaxTree.ParseExpression("SUM('Sales'[Amount]) + COUNTROWS('Sales')");
var tableRename = DaxRefactorer.RenameTable(salesTree, "Sales", "Fact O'Brien");
// tableRename.UpdatedText == "SUM('Fact O''Brien'[Amount]) + COUNTROWS('Fact O''Brien')"

// 4. Editor & AI-agent caret context + underlined diagnostic explanations
var ctx = DaxEditorContext.AtOffset(tree, offset: 48); // InScopeSymbols, EnclosingCall, ActiveArgumentIndex
var explanations = DaxDiagnosticExplainer.ExplainAll(DaxSyntaxTree.ParseQuery("DEFINE MEASURE bad = 1 EVALUATE { 1 }"));
```

## Open DAX conformance suite (`conformance/v1`)

The repo includes a language-neutral, MIT-licensed JSON fixture corpus under [conformance/v1](conformance/README.md) with a formal JSON Schema ([conformance/schema.json](conformance/schema.json)) and zero-dependency validator (`python3 conformance/validate.py`). It covers operator precedence, quoting and escapes, column variation suffixes, operand `VAR` blocks, query `DEFINE` rules, `WITH VISUAL SHAPE`, GA UDFs, Visual Calculations, Window functions, lossless error recovery, formatting idempotency, and lexical scope/rename checks so C#, Rust (`DaxParse-RS`), TypeScript, and Python tools can share one open DAX test contract.

## Call from Python or Fabric Spark via Native AOT

Compile the standalone sample in [samples/NativeAotFfi](samples/NativeAotFfi/README.md) into a native shared library (`.so`, `.dylib`, or `.dll`) and call it from Python with `ctypes` and no .NET runtime required:

```bash
dotnet publish samples/NativeAotFfi/NativeAotFfi.csproj -c Release -r linux-x64 -warnaserror -o dist/native-ffi
python3 samples/NativeAotFfi/example.py dist/native-ffi/SemanticusDaxFfi.so
```

## Run tests and eval

```bash
./eval.sh
```

`./eval.sh` verifies zero library dependencies, builds in Release for `net8.0` and `net10.0` with zero warnings, runs the full conformance and stack-safety test suite on both runtimes, validates the multi-target `.nupkg`, executes the quickstart sample, and runs both a 12,000-parse round-trip benchmark and a 2,400-tree full AST traversal benchmark.

## Build a NuGet package locally

```bash
dotnet pack src/Semanticus.Dax/Semanticus.Dax.csproj -c Release -o dist
```

## Community ports

- **[DaxParse-RS](https://github.com/savoy9/DaxParse-RS)** by `@savoy9`: MIT-licensed Rust port of `dax-parser` with browser/Node WASM and Python/PyArrow bindings, using this C# library as its `.NET 8` differential oracle.

## Licence

MIT. See [LICENSE](LICENSE).
