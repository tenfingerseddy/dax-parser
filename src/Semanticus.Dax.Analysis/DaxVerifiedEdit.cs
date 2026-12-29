using Semanticus.Dax.Syntax;
using Semanticus.Dax.Text;

namespace Semanticus.Dax.Analysis;

/// <summary>
/// Result of a verified syntax refactoring or edit application, including exact <see cref="TextChange"/> spans
/// and post-edit parse verification confirming zero newly introduced syntax errors.
/// </summary>
public sealed class DaxVerifiedEdit
{
    internal DaxVerifiedEdit(
        string originalText,
        string updatedText,
        bool changed,
        bool verified,
        IReadOnlyList<TextChange> textChanges,
        TextChange minimalChange,
        IReadOnlyList<DaxDiagnostic> newDiagnostics,
        string? skippedReason)
    {
        OriginalText = originalText;
        UpdatedText = updatedText;
        Changed = changed;
        Verified = verified;
        TextChanges = textChanges;
        MinimalChange = minimalChange;
        NewDiagnostics = newDiagnostics;
        SkippedReason = skippedReason;
    }

    /// <summary>The original DAX source text prior to editing.</summary>
    public string OriginalText { get; }

    /// <summary>The resulting DAX source text (equal to <see cref="OriginalText"/> when skipped or unchanged).</summary>
    public string UpdatedText { get; }

    /// <summary><c>true</c> if <see cref="UpdatedText"/> differs from <see cref="OriginalText"/>.</summary>
    public bool Changed { get; }

    /// <summary><c>true</c> if the edit was applied cleanly and re-parsing produced zero new syntax errors.</summary>
    public bool Verified { get; }

    /// <summary>Individual non-overlapping <see cref="TextChange"/> edits in source order.</summary>
    public IReadOnlyList<TextChange> TextChanges { get; }

    /// <summary>Minimal single <see cref="TextChange"/> transforming <see cref="OriginalText"/> into <see cref="UpdatedText"/>.</summary>
    public TextChange MinimalChange { get; }

    /// <summary>Diagnostics present after applying the edit that were not present before.</summary>
    public IReadOnlyList<DaxDiagnostic> NewDiagnostics { get; }

    /// <summary>Human-readable reason why the refactoring was rejected or skipped, if any.</summary>
    public string? SkippedReason { get; }
}

/// <summary>
/// Comment-preserving, scope-aware, re-parse-verified DAX refactorings built on <see cref="DaxSyntaxTree"/>.
/// Automatically handles DAX identifier quoting and verifies zero new syntax errors after every edit.
/// </summary>
public static class DaxRefactorer
{
    /// <summary>
    /// Safely renames a locally declared <c>VAR</c> or UDF parameter located at <paramref name="offset"/>
    /// (on either its declaration or any of its references), preserving all comments, formatting, and
    /// leaving shadowed outer/inner symbols untouched.
    /// </summary>
    public static DaxVerifiedEdit RenameLocalSymbol(DaxSyntaxTree tree, int offset, string newName)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (string.IsNullOrWhiteSpace(newName))
            return Skipped(tree, "New symbol name cannot be empty.");
        if (!DaxSyntaxFacts.IsValidBareIdentifier(newName))
            return Skipped(tree, $"'{newName}' is not a valid DAX variable or parameter identifier.");

        var analysis = DaxScopeAnalyzer.Analyze(tree);
        var target = analysis.FindSymbolAtOffset(offset);
        if (target is null)
            return Skipped(tree, $"No local DAX variable or parameter found at offset {offset}.");

        if (target.Kind is not (DaxSymbolKind.LocalVariable or DaxSymbolKind.QueryVariable or DaxSymbolKind.UdfParameter))
            return Skipped(tree, $"Symbol '{target.Name}' ({target.Kind}) cannot be renamed with RenameLocalSymbol.");

        if (string.Equals(target.Name, newName, StringComparison.Ordinal))
            return Unchanged(tree);

        // Collision check: refuse if another symbol in the exact same scope already has newName.
        foreach (var sibling in analysis.Symbols)
        {
            if (ReferenceEquals(sibling, target)) continue;
            if (sibling.ScopeOwner.Position == target.ScopeOwner.Position &&
                sibling.ScopeOwner.Kind == target.ScopeOwner.Kind &&
                sibling.Name.Equals(newName, StringComparison.OrdinalIgnoreCase))
            {
                return Skipped(tree, $"Scope already declares a symbol named '{sibling.Name}'.");
            }
        }

        // Capture check: refuse if any reference to target sits inside an inner scope that declares newName.
        foreach (var r in target.References)
        {
            var visible = analysis.GetSymbolsInScopeAt(r.Span.Start);
            foreach (var inner in visible)
            {
                if (!ReferenceEquals(inner, target) &&
                    inner.Name.Equals(newName, StringComparison.OrdinalIgnoreCase) &&
                    inner.ScopeOwner.FullSpan.Length < target.ScopeOwner.FullSpan.Length)
                {
                    return Skipped(tree, $"Renaming '{target.Name}' to '{newName}' would be captured by inner declaration '{inner.Name}'.");
                }
            }
        }

        var changes = new List<TextChange>(target.References.Count + 1)
        {
            new(target.NameSpan, newName)
        };
        foreach (var r in target.References)
            changes.Add(new TextChange(r.Span, newName));

        return ApplyVerifiedEdits(tree, changes);
    }

    /// <summary>
    /// Safely renames all references and definition targets for table <paramref name="oldTableName"/> to
    /// <paramref name="newTableName"/>, preserving comments, variation suffixes, and automatic single-quote escaping.
    /// Bare table names bound to a local <c>VAR</c> or UDF parameter of the same name are left untouched.
    /// </summary>
    public static DaxVerifiedEdit RenameTable(DaxSyntaxTree tree, string oldTableName, string newTableName)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (string.IsNullOrWhiteSpace(oldTableName))
            return Skipped(tree, "Old table name cannot be empty.");
        if (string.IsNullOrWhiteSpace(newTableName))
            return Skipped(tree, "New table name cannot be empty.");

        var analysis = DaxScopeAnalyzer.Analyze(tree);
        var changes = new List<TextChange>();
        var seenSpans = new HashSet<int>();

        void AddQualifierEdit(NameSyntax qualifier)
        {
            if (!seenSpans.Add(qualifier.Span.Start)) return;
            var keepQuoted = qualifier is QuotedNameSyntax;
            var replacement = FormatTableName(newTableName, keepQuoted);
            if (!string.Equals(qualifier.ToString().Trim(), replacement, StringComparison.Ordinal))
                changes.Add(new TextChange(qualifier.Span, replacement));
        }

        foreach (var node in tree.Root.DescendantNodes())
        {
            switch (node)
            {
                case QualifiedNameSyntax qualified when qualified.QualifierName.Equals(oldTableName, StringComparison.OrdinalIgnoreCase):
                    AddQualifierEdit(qualified.Qualifier);
                    break;

                case TableDefinitionSyntax tableDef when GetNameValueText(tableDef.Name).Equals(oldTableName, StringComparison.OrdinalIgnoreCase):
                    AddQualifierEdit(tableDef.Name);
                    break;

                case EntityDefinitionSyntax entityDef when GetNameValueText(entityDef.Name).Equals(oldTableName, StringComparison.OrdinalIgnoreCase):
                    AddQualifierEdit(entityDef.Name);
                    break;

                case QuotedNameSyntax quoted
                    when quoted.Parent is not QualifiedNameSyntax
                         && quoted.ValueText.Equals(oldTableName, StringComparison.OrdinalIgnoreCase):
                    AddQualifierEdit(quoted);
                    break;

                case IdentifierNameSyntax ident
                    when ident.Parent is not (QualifiedNameSyntax or DottedNameSyntax or CallExpressionSyntax)
                         && ident.ValueText.Equals(oldTableName, StringComparison.OrdinalIgnoreCase)
                         && analysis.ResolveReference(ident) is null:
                    AddQualifierEdit(ident);
                    break;
            }
        }

        if (changes.Count == 0)
            return Unchanged(tree);

        return ApplyVerifiedEdits(tree, changes);
    }

    /// <summary>
    /// Safely renames a table-qualified column or measure (<c>'Table'[OldName]</c> or <c>Table[OldName]</c>)
    /// across expressions and query <c>DEFINE</c> targets, preserving any column variation suffix (<c>.[Date]</c>)
    /// and escaping embedded <c>]</c> characters automatically.
    /// </summary>
    public static DaxVerifiedEdit RenameQualifiedObject(
        DaxSyntaxTree tree,
        string tableName,
        string oldObjectName,
        string newObjectName)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (string.IsNullOrWhiteSpace(tableName))
            return Skipped(tree, "Table name cannot be empty.");
        if (string.IsNullOrWhiteSpace(oldObjectName))
            return Skipped(tree, "Old object name cannot be empty.");
        if (string.IsNullOrWhiteSpace(newObjectName))
            return Skipped(tree, "New object name cannot be empty.");

        var quotedNew = DaxSyntaxFacts.QuoteBracketedName(newObjectName);
        var changes = new List<TextChange>();

        foreach (var node in tree.Root.DescendantNodes())
        {
            if (node is QualifiedNameSyntax qualified &&
                qualified.QualifierName.Equals(tableName, StringComparison.OrdinalIgnoreCase) &&
                qualified.ObjectName.Equals(oldObjectName, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(qualified.Name.Identifier.Text, quotedNew, StringComparison.Ordinal))
                    changes.Add(new TextChange(qualified.Name.Span, quotedNew));
            }
        }

        if (changes.Count == 0)
            return Unchanged(tree);

        return ApplyVerifiedEdits(tree, changes);
    }

    /// <summary>
    /// Safely renames standalone unqualified bracketed references (<c>[OldMeasure]</c> -> <c>[NewMeasure]</c>),
    /// excluding qualified column parts (<c>'Table'[Col]</c>) and column variation suffixes (<c>.[Date]</c>).
    /// </summary>
    public static DaxVerifiedEdit RenameUnqualifiedReference(DaxSyntaxTree tree, string oldName, string newName)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (string.IsNullOrWhiteSpace(oldName))
            return Skipped(tree, "Old reference name cannot be empty.");
        if (string.IsNullOrWhiteSpace(newName))
            return Skipped(tree, "New reference name cannot be empty.");

        var quotedNew = DaxSyntaxFacts.QuoteBracketedName(newName);
        var changes = new List<TextChange>();

        foreach (var bracketed in tree.Root.GetUnqualifiedBracketedReferences())
        {
            if (bracketed.ValueText.Equals(oldName, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(bracketed.Identifier.Text, quotedNew, StringComparison.Ordinal))
            {
                changes.Add(new TextChange(bracketed.Span, quotedNew));
            }
        }

        if (changes.Count == 0)
            return Unchanged(tree);

        return ApplyVerifiedEdits(tree, changes);
    }

    /// <summary>
    /// Applies <paramref name="changes"/> to <paramref name="tree"/>, re-parses with the exact same
    /// <see cref="DaxParseOptions"/>, and verifies that zero new syntax errors were introduced.
    /// </summary>
    public static DaxVerifiedEdit ApplyVerifiedEdits(DaxSyntaxTree tree, IEnumerable<TextChange> changes)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (changes is null) throw new ArgumentNullException(nameof(changes));

        var ordered = changes.OrderBy(c => c.Span.Start).ToArray();
        var originalText = tree.Text.ToString();
        if (ordered.Length == 0)
            return Unchanged(tree);

        for (var i = 1; i < ordered.Length; i++)
        {
            if (ordered[i].Span.Start < ordered[i - 1].Span.End)
                return Skipped(tree, "Proposed edits overlap.");
        }

        var updatedSourceText = tree.Text.WithChanges(ordered);
        var updatedText = updatedSourceText.ToString();
        var changed = !string.Equals(originalText, updatedText, StringComparison.Ordinal);

        var beforeErrors = CountErrorsByCode(tree.GetDiagnostics());
        var reparsed = DaxSyntaxTree.Parse(updatedSourceText, tree.Options);
        var afterDiags = reparsed.GetDiagnostics();

        var newDiagnostics = new List<DaxDiagnostic>();
        var seenCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var d in afterDiags)
        {
            if (d.Severity != DaxDiagnosticSeverity.Error) continue;
            seenCounts.TryGetValue(d.Code, out var count);
            count++;
            seenCounts[d.Code] = count;
            beforeErrors.TryGetValue(d.Code, out var prevCount);
            if (count > prevCount)
                newDiagnostics.Add(d);
        }

        var roundTripOk = string.Equals(reparsed.Root.ToFullString(), updatedText, StringComparison.Ordinal);
        var verified = roundTripOk && newDiagnostics.Count == 0;
        var minimal = changed
            ? tree.Text.GetTextChange(updatedSourceText)
            : new TextChange(new TextSpan(0, 0), string.Empty);

        return new DaxVerifiedEdit(
            originalText,
            updatedText,
            changed,
            verified,
            ordered,
            minimal,
            newDiagnostics,
            verified ? null : $"Edit introduced {newDiagnostics.Count} new syntax error(s).");
    }

    private static string GetNameValueText(NameSyntax name) => name switch
    {
        IdentifierNameSyntax id => id.ValueText,
        QuotedNameSyntax q => q.ValueText,
        BracketedNameSyntax b => b.ValueText,
        DottedNameSyntax d => d.ValueText,
        QualifiedNameSyntax qual => $"{qual.QualifierName}[{qual.ObjectName}]",
        _ => name.ToString().Trim()
    };

    private static string FormatTableName(string name, bool preferQuoted)
    {
        if (preferQuoted || !DaxSyntaxFacts.IsValidBareIdentifier(name))
            return DaxSyntaxFacts.QuoteTableName(name);
        return name;
    }

    private static Dictionary<string, int> CountErrorsByCode(IReadOnlyList<DaxDiagnostic> diagnostics)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var d in diagnostics)
        {
            if (d.Severity != DaxDiagnosticSeverity.Error) continue;
            counts.TryGetValue(d.Code, out var c);
            counts[d.Code] = c + 1;
        }
        return counts;
    }

    private static DaxVerifiedEdit Unchanged(DaxSyntaxTree tree)
    {
        var text = tree.Text.ToString();
        return new DaxVerifiedEdit(
            text, text, changed: false, verified: true,
            Array.Empty<TextChange>(), new TextChange(new TextSpan(0, 0), string.Empty),
            Array.Empty<DaxDiagnostic>(), skippedReason: null);
    }

    private static DaxVerifiedEdit Skipped(DaxSyntaxTree tree, string reason)
    {
        var text = tree.Text.ToString();
        return new DaxVerifiedEdit(
            text, text, changed: false, verified: false,
            Array.Empty<TextChange>(), new TextChange(new TextSpan(0, 0), string.Empty),
            Array.Empty<DaxDiagnostic>(), skippedReason: reason);
    }
}
