# Open DAX Conformance Suite (`conformance/v1`)

A language-neutral, MIT-licensed DAX grammar, recovery, formatting, and lexical-scope fixture corpus for parser and tooling authors in C#, Rust (including [DaxParse-RS](https://github.com/savoy9/DaxParse-RS)), TypeScript, Python, or Go.

## Goals

1. **One open grammar contract:** Pin tricky real-world Power BI Desktop and Microsoft Fabric DAX syntax (operator precedence, operand `VAR` blocks, column variations, `DEFINE` target rules, `WITH VISUAL SHAPE`, GA UDFs, Visual Calculations, Window functions, and `INFO.VIEW.*` DMVs).
2. **Lossless round-trip everywhere:** Every valid and invalid fixture must reconstruct its exact input text (`ToFullString() == source`) without dropping a single character, comment, or whitespace span.
3. **Zero external dependencies:** Fixtures are plain UTF-8 JSON files validated by `conformance/schema.json` and `conformance/validate.py`.

## Layout

| File | Coverage |
| --- | --- |
| `v1/01-expressions-and-precedence.json` | Operator ladder, right-associative `^`, literals, table/row constructors, omitted arguments, external `@` parameters |
| `v1/02-names-quoting-and-variations.json` | Quoted/bracketed escaping, qualified names, dotted calls, column variation suffixes (`'Fact'[Date].[Date]`), contextual `TOTAL` |
| `v1/03-variables-and-scoping.json` | Sequential `VAR`/`RETURN`, operand `VAR` blocks (`3 * VAR x = 4 RETURN x + 1`), shadowing, recovery |
| `v1/04-queries-and-visual-shape.json` | `DEFINE` (`MEASURE`/`COLUMN`/`TABLE`/`VAR`/`FUNCTION`/`MPARAMETER`/`ENTITY`), annotations, target validation (`DAXP1207`-`1209`), `WITH VISUAL SHAPE`, `EVALUATE`, `ORDER BY`, `START AT`, `INFO.VIEW.*` |
| `v1/05-udfs-and-visual-calcs.json` | GA UDF parameter type hints (`ANYREF`/`CALENDARREF`/`COLUMNREF`/`MEASUREREF`/`TABLEREF`), defaults, `///` doc comments, Visual Calculations, Window functions, weekly time intelligence |
| `v1/06-comments-trivia-and-recovery.json` | `//`, `--`, `///`, `/* */` comments, Unicode whitespace, malformed DAX lossless recovery |
| `v1/07-analysis-and-refactoring.json` | Lexical scope bindings, shadowing, unused variables, local vs external dependencies, safe comment-preserving renames |

## Validate the corpus

```bash
python3 conformance/validate.py
```

## Contributing a new case

1. Add a fixture with a unique `id` (for example `DAX-04-025`) to the matching `conformance/v1/*.json` file.
2. Note whether the syntax was checked against Power BI Desktop or Fabric DAX Query View in `notes`.
3. Run `python3 conformance/validate.py` and `./eval.sh` (or your own parser's conformance runner).
