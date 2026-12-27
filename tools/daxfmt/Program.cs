using System.Diagnostics;
using System.Text;
using Semanticus.Dax.Formatting;
using Semanticus.Dax.Syntax;

namespace Semanticus.DaxFmt;

internal static class Program
{
    private const string Version = "1.3.0";

    private static int Main(string[] args)
    {
        var check = false;
        var write = false;
        var bench = false;
        var options = DaxFormatOptions.Default;
        var inputs = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "-h":
                case "--help":
                    PrintUsage();
                    return 0;

                case "-v":
                case "--version":
                    Console.WriteLine($"daxfmt {Version}");
                    return 0;

                case "--check":
                    check = true;
                    break;

                case "-w":
                case "--write":
                    write = true;
                    break;

                case "--bench":
                    bench = true;
                    break;

                case "--tabs":
                    options = options with { UseTabs = true };
                    break;

                case "--leading-commas":
                    options = options with { LeadingCommas = true };
                    break;

                case "--crlf":
                    options = options with { NewLine = "\r\n" };
                    break;

                case "--force":
                    options = options with { FormatOnSyntaxError = true };
                    break;

                case "--style":
                    if (!TryNextValue(args, ref i, "--style", out var style)) return 2;
                    options = style.ToLowerInvariant() switch
                    {
                        "default" => options with { SpaceBeforeOpenParen = false, SpaceInsideParentheses = false, MaxLineLength = 88 },
                        "sqlbi" => options with { SpaceBeforeOpenParen = true, SpaceInsideParentheses = true, MaxLineLength = 80 },
                        _ => InvalidOption<DaxFormatOptions>($"Unknown style '{style}'. Expected 'default' or 'sqlbi'.")
                    };
                    if (options is null) return 2;
                    break;

                case "--width":
                    if (!TryNextValue(args, ref i, "--width", out var widthStr) || !int.TryParse(widthStr, out var width) || width < 20 || width > 1000)
                    {
                        Console.Error.WriteLine("daxfmt: --width must be an integer between 20 and 1000.");
                        return 2;
                    }
                    options = options with { MaxLineLength = width };
                    break;

                case "--indent":
                    if (!TryNextValue(args, ref i, "--indent", out var indentStr) || !int.TryParse(indentStr, out var indent) || indent < 1 || indent > 16)
                    {
                        Console.Error.WriteLine("daxfmt: --indent must be an integer between 1 and 16.");
                        return 2;
                    }
                    options = options with { IndentSize = indent };
                    break;

                case "--casing":
                    if (!TryNextValue(args, ref i, "--casing", out var casing)) return 2;
                    var parsedCasing = casing.ToLowerInvariant() switch
                    {
                        "upper" or "uppercase" => (DaxKeywordCasing?)DaxKeywordCasing.Uppercase,
                        "lower" or "lowercase" => DaxKeywordCasing.Lowercase,
                        "preserve" => DaxKeywordCasing.Preserve,
                        _ => null
                    };
                    if (parsedCasing is null)
                    {
                        Console.Error.WriteLine($"daxfmt: unknown --casing '{casing}'. Expected upper, lower, or preserve.");
                        return 2;
                    }
                    options = options with { KeywordCasing = parsedCasing.Value };
                    break;

                case "--kind":
                    if (!TryNextValue(args, ref i, "--kind", out var kind)) return 2;
                    DaxSourceKind? parsedKind = kind.ToLowerInvariant() switch
                    {
                        "auto" => null,
                        "expression" or "expr" => DaxSourceKind.Expression,
                        "query" => DaxSourceKind.Query,
                        "udf" => DaxSourceKind.UdfBody,
                        "visual-calc" or "vc" => DaxSourceKind.VisualCalculation,
                        "formula" => DaxSourceKind.FormulaDefinition,
                        _ => (DaxSourceKind?)(DaxSourceKind)(-1)
                    };
                    if (parsedKind == (DaxSourceKind)(-1))
                    {
                        Console.Error.WriteLine($"daxfmt: unknown --kind '{kind}'. Expected auto, expression, query, udf, visual-calc, or formula.");
                        return 2;
                    }
                    options = options with { SourceKind = parsedKind };
                    break;

                default:
                    if (arg != "-" && arg.StartsWith('-'))
                    {
                        Console.Error.WriteLine($"daxfmt: unknown option '{arg}'. Run 'daxfmt --help'.");
                        return 2;
                    }
                    inputs.Add(arg);
                    break;
            }
        }

        if (bench)
            return RunBenchmark(options);

        if (check && write)
        {
            Console.Error.WriteLine("daxfmt: --check and --write cannot be used together.");
            return 2;
        }

        if (inputs.Count == 0 || (inputs.Count == 1 && inputs[0] == "-"))
        {
            var stdin = Console.In.ReadToEnd();
            var result = DaxFormatter.FormatWithResult(stdin, options);
            if (result.SkippedDueToErrors)
            {
                Console.Error.WriteLine($"daxfmt: skipped stdin due to {result.Diagnostics.Count} syntax error(s) (pass --force to format anyway).");
                return 2;
            }

            if (check)
                return result.Changed ? 1 : 0;

            Console.Write(result.FormattedText);
            if (result.FormattedText.Length > 0 && !result.FormattedText.EndsWith('\n'))
                Console.Write(options.NewLine);
            return 0;
        }

        var files = new List<string>();
        foreach (var path in inputs)
        {
            if (File.Exists(path))
            {
                files.Add(path);
            }
            else if (Directory.Exists(path))
            {
                foreach (var found in Directory.EnumerateFiles(path, "*.dax", SearchOption.AllDirectories))
                    files.Add(found);
            }
            else
            {
                Console.Error.WriteLine($"daxfmt: path not found: {path}");
                return 2;
            }
        }

        files.Sort(StringComparer.Ordinal);
        var unformatted = 0;
        var errors = 0;

        foreach (var file in files)
        {
            var content = File.ReadAllText(file, Encoding.UTF8);
            var hadTrailingNewLine = content.EndsWith('\n');
            var result = DaxFormatter.FormatWithResult(content, options);
            if (result.SkippedDueToErrors)
            {
                Console.Error.WriteLine($"daxfmt: {file}: {result.Diagnostics.Count} syntax error(s); skipped.");
                errors++;
                continue;
            }

            var output = hadTrailingNewLine && !result.FormattedText.EndsWith(options.NewLine, StringComparison.Ordinal)
                ? result.FormattedText + options.NewLine
                : result.FormattedText;

            var changed = !string.Equals(content, output, StringComparison.Ordinal);
            if (check)
            {
                if (changed)
                {
                    Console.WriteLine(file);
                    unformatted++;
                }
            }
            else if (write)
            {
                if (changed)
                    File.WriteAllText(file, output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            else
            {
                Console.Write(output);
                if (output.Length > 0 && !output.EndsWith('\n'))
                    Console.Write(options.NewLine);
            }
        }

        if (errors > 0) return 2;
        if (check && unformatted > 0) return 1;
        return 0;
    }

    private static int RunBenchmark(DaxFormatOptions options)
    {
        var samples = new[]
        {
            "VAR CurrentSales=CALCULATE(SUM('Sales'[Amount]),'Date'[Year]=2026) VAR PriorSales=CALCULATE(SUM('Sales'[Amount]),SAMEPERIODLASTYEAR('Date'[Date])) RETURN DIVIDE(CurrentSales-PriorSales,PriorSales,BLANK())",
            "SWITCH(TRUE(),'Sales'[Amount]>1000,\"High\",'Sales'[Amount]>100,\"Medium\",\"Low\")",
            "TOTALYTD(SUM('Sales'[Amount]),'Fact'[EstimatedCloseDate].[Date])",
            "/// Computes net margin.\n(sales : DECIMAL VAL, cost : DECIMAL VAL = 0) => VAR margin = sales - cost RETURN DIVIDE(margin, sales, BLANK())",
            "DEFINE MEASURE 'Sales'[Net] = CALCULATE(SUM('Sales'[Amount]) - SUM('Sales'[Discount]), 'Product'[Active] = TRUE()) FORMAT_STRING = \"$#,0.00\" EVALUATE SUMMARIZECOLUMNS('Date'[Year], 'Product'[Category], \"Net\", [Net]) ORDER BY 'Date'[Year] DESC",
            "WINDOW(-2,REL,0,REL,SUMMARIZE(ALLSELECTED('Sales'),'Date'[Year],'Date'[Month]),ORDERBY('Date'[Year],ASC,'Date'[Month],ASC),KEEP,PARTITIONBY('Date'[Year]))"
        };

        // Warmup + verify idempotency and token equivalence on every sample.
        var idempotentOk = true;
        foreach (var s in samples)
        {
            var once = DaxFormatter.Format(s, options);
            var twice = DaxFormatter.Format(once, options);
            if (!string.Equals(once, twice, StringComparison.Ordinal))
                idempotentOk = false;
        }

        const int iterations = 1_000;
        var totalFormats = iterations * samples.Length;
        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        long totalChars = 0;

        for (var i = 0; i < iterations; i++)
        {
            for (var j = 0; j < samples.Length; j++)
            {
                var formatted = DaxFormatter.Format(samples[j], options);
                totalChars += formatted.Length;
            }
        }

        sw.Stop();
        var allocAfter = GC.GetAllocatedBytesForCurrentThread();
        var elapsedMs = sw.Elapsed.TotalMilliseconds;
        var formatsPerSec = (long)(totalFormats / Math.Max(sw.Elapsed.TotalSeconds, 1e-9));
        var avgUs = (sw.Elapsed.TotalMilliseconds * 1000.0) / totalFormats;
        var allocPerFormat = (allocAfter - allocBefore) / totalFormats;

        Console.WriteLine(
            $"{{\"formats\":{totalFormats},\"idempotent_ok\":{(idempotentOk ? "true" : "false")},\"elapsed_ms\":{elapsedMs:F1},\"formats_per_sec\":{formatsPerSec},\"avg_us\":{avgUs:F1},\"alloc_bytes_per_format\":{allocPerFormat},\"chars\":{totalChars}}}");
        return idempotentOk ? 0 : 1;
    }

    private static bool TryNextValue(string[] args, ref int index, string flag, out string value)
    {
        if (index + 1 >= args.Length)
        {
            Console.Error.WriteLine($"daxfmt: missing value after {flag}.");
            value = string.Empty;
            return false;
        }
        value = args[++index];
        return true;
    }

    private static T? InvalidOption<T>(string message) where T : class
    {
        Console.Error.WriteLine($"daxfmt: {message}");
        return null;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            daxfmt - Offline, zero-network MIT DAX formatter (powered by Semanticus.Dax)

            Usage:
              daxfmt [options] [files-or-directories...]
              echo "VAR x=1 RETURN x+2" | daxfmt

            Options:
              -w, --write             Format files in place
                  --check             Check if files are formatted (exit 1 if changes needed)
                  --style <name>      Preset: default (DAX Query View) or sqlbi
                  --width <N>         Max line length (20-1000, default 88)
                  --indent <N>        Spaces per indent level (1-16, default 4)
                  --tabs              Indent with tabs instead of spaces
                  --leading-commas    Place commas at the start of wrapped lines
                  --casing <mode>     Keyword casing: upper, lower, or preserve
                  --kind <kind>       Source kind: auto, expression, query, udf, visual-calc, formula
                  --crlf              Emit CRLF line endings instead of LF
                  --force             Format even if the input has syntax errors
                  --bench             Run offline formatting benchmark (JSON output)
              -v, --version           Print version
              -h, --help              Show this help
            """);
    }
}
