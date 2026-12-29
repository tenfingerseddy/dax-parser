using Semanticus.Dax.Syntax;
using Semanticus.Dax.Text;

namespace Semanticus.Dax.Analysis;

/// <summary>
/// Result of lexical scope and dependency analysis over a <see cref="DaxSyntaxTree"/>.
/// Tracks <c>VAR</c> declarations, UDF parameters, query <c>DEFINE</c> symbols, shadowing,
/// unused declarations, and local dependency edges without needing a live semantic model.
/// </summary>
public sealed class DaxScopeAnalysis
{
    private readonly Dictionary<int, DaxSymbol> _symbolsByDeclSpanStart;
    private readonly Dictionary<int, DaxSymbolReference> _refsBySpanStart;

    internal DaxScopeAnalysis(
        DaxSyntaxTree tree,
        IReadOnlyList<DaxSymbol> symbols,
        IReadOnlyList<DaxSymbolReference> references,
        DaxDependencyGraph dependencyGraph,
        Dictionary<int, DaxSymbol> symbolsByDeclSpanStart,
        Dictionary<int, DaxSymbolReference> refsBySpanStart)
    {
        Tree = tree;
        Symbols = symbols;
        References = references;
        DependencyGraph = dependencyGraph;
        _symbolsByDeclSpanStart = symbolsByDeclSpanStart;
        _refsBySpanStart = refsBySpanStart;
    }

    /// <summary>The analyzed syntax tree.</summary>
    public DaxSyntaxTree Tree { get; }

    /// <summary>All locally declared symbols in source order.</summary>
    public IReadOnlyList<DaxSymbol> Symbols { get; }

    /// <summary>All resolved references to local symbols in source order.</summary>
    public IReadOnlyList<DaxSymbolReference> References { get; }

    /// <summary>Extracted local and external dependency graph.</summary>
    public DaxDependencyGraph DependencyGraph { get; }

    /// <summary>All unused local <c>VAR</c> declarations.</summary>
    public IEnumerable<DaxSymbol> UnusedVariables
        => Symbols.Where(s => s.Kind is DaxSymbolKind.LocalVariable or DaxSymbolKind.QueryVariable && !s.IsReferenced);

    /// <summary>All unused UDF parameters.</summary>
    public IEnumerable<DaxSymbol> UnusedParameters
        => Symbols.Where(s => s.Kind == DaxSymbolKind.UdfParameter && !s.IsReferenced);

    /// <summary>All declarations that shadow an outer declaration of the same name.</summary>
    public IEnumerable<DaxSymbol> ShadowedSymbols
        => Symbols.Where(s => s.ShadowedSymbol is not null);

    /// <summary>All duplicate declarations sharing a name in the exact same scope.</summary>
    public IEnumerable<DaxSymbol> DuplicateSymbols
        => Symbols.Where(s => s.DuplicateOf is not null);

    /// <summary>
    /// Resolves the <see cref="DaxSymbol"/> declared or referenced at <paramref name="offset"/>,
    /// or returns <c>null</c> if no local symbol occupies that position.
    /// </summary>
    public DaxSymbol? FindSymbolAtOffset(int offset)
    {
        foreach (var sym in Symbols)
        {
            if (offset >= sym.NameSpan.Start && offset <= sym.NameSpan.End)
                return sym;
        }

        foreach (var r in References)
        {
            if (offset >= r.Span.Start && offset <= r.Span.End)
                return r.Symbol;
        }

        return null;
    }

    /// <summary>Resolves the <see cref="DaxSymbol"/> referenced by <paramref name="identifier"/>, if any.</summary>
    public DaxSymbol? ResolveReference(IdentifierNameSyntax identifier)
    {
        if (identifier is null) throw new ArgumentNullException(nameof(identifier));
        return _refsBySpanStart.TryGetValue(identifier.Span.Start, out var r) ? r.Symbol : null;
    }

    /// <summary>Returns the <see cref="DaxSymbol"/> declared by <paramref name="declaringNode"/>, if any.</summary>
    public DaxSymbol? GetDeclaredSymbol(SyntaxNode declaringNode)
    {
        if (declaringNode is null) throw new ArgumentNullException(nameof(declaringNode));
        foreach (var sym in Symbols)
            if (sym.DeclaringNode.Position == declaringNode.Position && sym.DeclaringNode.Kind == declaringNode.Kind)
                return sym;
        return null;
    }

    /// <summary>
    /// Returns all locally declared symbols visible at <paramref name="offset"/> (nearest inner binding wins on shadowed names).
    /// </summary>
    public IReadOnlyList<DaxSymbol> GetSymbolsInScopeAt(int offset)
    {
        var bestByName = new Dictionary<string, DaxSymbol>(StringComparer.OrdinalIgnoreCase);

        foreach (var sym in Symbols)
        {
            if (offset < sym.ScopeStartOffset) continue;
            var ownerSpan = sym.ScopeOwner.FullSpan;
            if (offset < ownerSpan.Start || offset > ownerSpan.End) continue;

            if (!bestByName.TryGetValue(sym.Name, out var existing) ||
                sym.ScopeOwner.FullSpan.Length <= existing.ScopeOwner.FullSpan.Length)
            {
                bestByName[sym.Name] = sym;
            }
        }

        return bestByName.Values.OrderBy(s => s.NameSpan.Start).ToArray();
    }

    internal bool TryGetSymbolByDeclStart(int start, out DaxSymbol? symbol)
        => _symbolsByDeclSpanStart.TryGetValue(start, out symbol);
}

/// <summary>
/// Performs deterministic, syntax-only lexical scope and dependency analysis over any <see cref="DaxSyntaxTree"/>.
/// </summary>
public static class DaxScopeAnalyzer
{
    /// <summary>Analyzes lexical scopes, symbol bindings, shadowing, and local dependencies for <paramref name="tree"/>.</summary>
    public static DaxScopeAnalysis Analyze(DaxSyntaxTree tree)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        var collector = new ScopeCollector(tree);
        collector.Run(tree.Root);
        return collector.Build();
    }

    /// <summary>Parses and analyzes <paramref name="source"/> using <paramref name="options"/>.</summary>
    public static DaxScopeAnalysis Analyze(string source, DaxParseOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var tree = DaxSyntaxTree.Parse(DaxSourceText.From(source), options, cancellationToken);
        return Analyze(tree);
    }

    private sealed class ScopeFrame(SyntaxNode owner, ScopeFrame? parent)
    {
        internal SyntaxNode Owner { get; } = owner;
        internal ScopeFrame? Parent { get; } = parent;
        internal Dictionary<string, DaxSymbol> ValueBindings { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, DaxSymbol> FunctionBindings { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, DaxSymbol> MeasureBindings { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal DaxSymbol? LookupValue(string name)
        {
            for (var cur = this; cur is not null; cur = cur.Parent)
                if (cur.ValueBindings.TryGetValue(name, out var sym))
                    return sym;
            return null;
        }

        internal DaxSymbol? LookupFunction(string name)
        {
            for (var cur = this; cur is not null; cur = cur.Parent)
                if (cur.FunctionBindings.TryGetValue(name, out var sym))
                    return sym;
            return null;
        }

        internal DaxSymbol? LookupMeasure(string name)
        {
            for (var cur = this; cur is not null; cur = cur.Parent)
                if (cur.MeasureBindings.TryGetValue(name, out var sym))
                    return sym;
            return null;
        }
    }

    private sealed class ScopeCollector(DaxSyntaxTree tree)
    {
        private readonly List<DaxSymbol> _symbols = new();
        private readonly List<DaxSymbolReference> _references = new();
        private readonly List<DaxDependencyEdge> _edges = new();
        private readonly Dictionary<int, DaxSymbol> _symbolsByDeclStart = new();
        private readonly Dictionary<int, DaxSymbolReference> _refsBySpanStart = new();
        private readonly HashSet<string> _externalTables = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _externalQualified = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _externalUnqualified = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _externalFunctions = new(StringComparer.OrdinalIgnoreCase);

        private string _currentOwnerName = "<root>";

        internal void Run(CompilationUnitSyntax root)
        {
            var rootScope = new ScopeFrame(root, null);

            if (root is QueryCompilationUnitSyntax query)
            {
                if (query.DefineSection is not null)
                    ProcessDefineSection(query.DefineSection, rootScope);

                if (query.VisualShape is not null)
                    VisitNode(query.VisualShape, rootScope);

                foreach (var stmt in query.Statements)
                    VisitNode(stmt, rootScope);
                return;
            }

            VisitNode(root, rootScope);
        }

        private void ProcessDefineSection(DefineSectionSyntax define, ScopeFrame queryScope)
        {
            // Pass 1: Register query measures, columns, tables, functions, mparameters, and entities
            // so forward references between DEFINE measures/functions resolve cleanly.
            foreach (var def in define.Definitions)
            {
                switch (def)
                {
                    case MeasureDefinitionSyntax m:
                    {
                        var fullName = FormatName(m.Name);
                        var sym = RegisterSymbol(fullName, DaxSymbolKind.QueryMeasure, m, m.Name.Span, queryScope, define.FullSpan.Start, isFunction: false, isMeasure: true);
                        if (m.Name is QualifiedNameSyntax q)
                            queryScope.MeasureBindings.TryAdd(q.ObjectName, sym);
                        else if (m.Name is BracketedNameSyntax b)
                            queryScope.MeasureBindings.TryAdd(b.ValueText, sym);
                        break;
                    }
                    case ColumnDefinitionSyntax c:
                        RegisterSymbol(FormatName(c.Name), DaxSymbolKind.QueryColumn, c, c.Name.Span, queryScope, define.FullSpan.Start, isFunction: false, isMeasure: false);
                        break;
                    case TableDefinitionSyntax t:
                        RegisterSymbol(GetNameValueText(t.Name), DaxSymbolKind.QueryTable, t, t.Name.Span, queryScope, define.FullSpan.Start, isFunction: false, isMeasure: false);
                        break;
                    case FunctionDefinitionSyntax f:
                        RegisterSymbol(GetNameValueText(f.Name), DaxSymbolKind.QueryFunction, f, f.Name.Span, queryScope, define.FullSpan.Start, isFunction: true, isMeasure: false);
                        break;
                    case MParameterDefinitionSyntax mp:
                        RegisterSymbol(GetNameValueText(mp.Name), DaxSymbolKind.QueryMParameter, mp, mp.Name.Span, queryScope, define.FullSpan.Start, isFunction: false, isMeasure: false);
                        break;
                    case EntityDefinitionSyntax e:
                        RegisterSymbol(GetNameValueText(e.Name), DaxSymbolKind.QueryEntity, e, e.Name.Span, queryScope, define.FullSpan.Start, isFunction: false, isMeasure: false);
                        break;
                }
            }

            // Pass 2: Analyze definition bodies in source order; DEFINE VAR declarations enter scope sequentially.
            foreach (var def in define.Definitions)
            {
                var prevOwner = _currentOwnerName;
                switch (def)
                {
                    case QueryVariableDefinitionSyntax qv:
                    {
                        _currentOwnerName = qv.Identifier.Text;
                        VisitNode(qv.Initializer, queryScope);
                        if (!qv.Identifier.IsMissing && qv.Identifier.Text.Length > 0)
                            RegisterSymbol(qv.Identifier.Text, DaxSymbolKind.QueryVariable, qv, qv.Identifier.Span, queryScope, qv.Span.End, isFunction: false, isMeasure: false);
                        break;
                    }
                    case MeasureDefinitionSyntax m:
                        _currentOwnerName = FormatName(m.Name);
                        VisitNode(m.Expression, queryScope);
                        foreach (var a in m.Annotations) VisitNode(a.Value, queryScope);
                        break;
                    case ColumnDefinitionSyntax c:
                        _currentOwnerName = FormatName(c.Name);
                        VisitNode(c.Expression, queryScope);
                        foreach (var a in c.Annotations) VisitNode(a.Value, queryScope);
                        break;
                    case TableDefinitionSyntax t:
                        _currentOwnerName = GetNameValueText(t.Name);
                        VisitNode(t.Expression, queryScope);
                        foreach (var a in t.Annotations) VisitNode(a.Value, queryScope);
                        break;
                    case FunctionDefinitionSyntax f:
                        _currentOwnerName = GetNameValueText(f.Name);
                        VisitNode(f.Lambda, queryScope);
                        foreach (var a in f.Annotations) VisitNode(a.Value, queryScope);
                        break;
                    case MParameterDefinitionSyntax mp:
                        _currentOwnerName = GetNameValueText(mp.Name);
                        VisitNode(mp.Expression, queryScope);
                        foreach (var a in mp.Annotations) VisitNode(a.Value, queryScope);
                        break;
                    case EntityDefinitionSyntax e:
                        _currentOwnerName = GetNameValueText(e.Name);
                        VisitNode(e.Expression, queryScope);
                        foreach (var a in e.Annotations) VisitNode(a.Value, queryScope);
                        break;
                }
                _currentOwnerName = prevOwner;
            }
        }

        private void VisitNode(SyntaxNode node, ScopeFrame scope)
        {
            switch (node)
            {
                case VariableExpressionSyntax varExpr:
                    VisitVariableExpression(varExpr, scope);
                    return;

                case LambdaExpressionSyntax lambda:
                    VisitLambda(lambda, scope);
                    return;

                case CallExpressionSyntax call:
                    VisitCallExpression(call, scope);
                    return;

                case VariationExpressionSyntax variation:
                    // Visit base column only; variation suffix .[Date] is not a standalone reference.
                    VisitNode(variation.Column, scope);
                    return;

                case QualifiedNameSyntax qualified:
                {
                    var table = qualified.QualifierName;
                    var formatted = $"{DaxSyntaxFacts.QuoteTableName(table)}{DaxSyntaxFacts.QuoteBracketedName(qualified.ObjectName)}";
                    var localMeasure = scope.LookupMeasure(formatted);
                    if (localMeasure is not null)
                    {
                        RecordReference(localMeasure, qualified, qualified.Span);
                    }
                    else
                    {
                        _externalTables.Add(table);
                        _externalQualified.Add(formatted);
                        _edges.Add(new DaxDependencyEdge(_currentOwnerName, formatted, "QualifiedReference", qualified.Span));
                    }
                    return;
                }

                case BracketedNameSyntax bracketed:
                {
                    var name = bracketed.ValueText;
                    var localMeasure = scope.LookupMeasure(name);
                    if (localMeasure is not null)
                    {
                        RecordReference(localMeasure, bracketed, bracketed.Span);
                    }
                    else
                    {
                        _externalUnqualified.Add(name);
                        _edges.Add(new DaxDependencyEdge(_currentOwnerName, DaxSyntaxFacts.QuoteBracketedName(name), "UnqualifiedReference", bracketed.Span));
                    }
                    return;
                }

                case IdentifierNameSyntax ident:
                {
                    var resolved = scope.LookupValue(ident.ValueText);
                    if (resolved is not null)
                    {
                        RecordReference(resolved, ident, ident.Span);
                    }
                    return;
                }

                case BinaryExpressionSyntax binary:
                    VisitBinaryIterative(binary, scope);
                    return;

                default:
                    foreach (var child in node.ChildNodes())
                        VisitNode(child, scope);
                    return;
            }
        }

        private void VisitBinaryIterative(BinaryExpressionSyntax root, ScopeFrame scope)
        {
            var stack = new Stack<SyntaxNode>(8);
            stack.Push(root);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (current is BinaryExpressionSyntax bin)
                {
                    stack.Push(bin.Right);
                    stack.Push(bin.Left);
                }
                else
                {
                    VisitNode(current, scope);
                }
            }
        }

        private void VisitVariableExpression(VariableExpressionSyntax varExpr, ScopeFrame outerScope)
        {
            var localScope = new ScopeFrame(varExpr, outerScope);
            var prevOwner = _currentOwnerName;

            foreach (var decl in varExpr.Declarations)
            {
                var name = decl.Identifier.Text;
                _currentOwnerName = name.Length > 0 ? name : prevOwner;
                // Evaluate initializer BEFORE registering the variable so VAR x = x + 1 binds x to the outer scope.
                VisitNode(decl.Initializer, localScope);

                if (!decl.Identifier.IsMissing && name.Length > 0)
                {
                    RegisterSymbol(
                        name,
                        DaxSymbolKind.LocalVariable,
                        decl,
                        decl.Identifier.Span,
                        localScope,
                        decl.Span.End,
                        isFunction: false,
                        isMeasure: false);
                }
            }

            _currentOwnerName = prevOwner;
            VisitNode(varExpr.Return.Expression, localScope);
        }

        private void VisitLambda(LambdaExpressionSyntax lambda, ScopeFrame outerScope)
        {
            var lambdaScope = new ScopeFrame(lambda, outerScope);

            foreach (var param in lambda.ParameterList.Parameters)
            {
                if (param.Default is not null)
                    VisitNode(param.Default.Expression, outerScope);

                if (!param.Identifier.IsMissing && param.Identifier.Text.Length > 0)
                {
                    RegisterSymbol(
                        param.Identifier.Text,
                        DaxSymbolKind.UdfParameter,
                        param,
                        param.Identifier.Span,
                        lambdaScope,
                        lambda.ArrowToken.Span.End,
                        isFunction: false,
                        isMeasure: false);
                }
            }

            VisitNode(lambda.Body, lambdaScope);
        }

        private void VisitCallExpression(CallExpressionSyntax call, ScopeFrame scope)
        {
            var fnName = call.FunctionName;
            var localFn = scope.LookupFunction(fnName);
            if (localFn is not null)
            {
                RecordReference(localFn, call.Name, call.Name.Span);
            }
            else if (fnName.Length > 0)
            {
                _externalFunctions.Add(fnName);
                _edges.Add(new DaxDependencyEdge(_currentOwnerName, fnName, "FunctionCall", call.Name.Span));
            }

            foreach (var arg in call.ArgumentList.Arguments)
            {
                if (arg is ArgumentSyntax a)
                    VisitNode(a.Expression, scope);
            }
        }

        private DaxSymbol RegisterSymbol(
            string name,
            DaxSymbolKind kind,
            SyntaxNode declaringNode,
            TextSpan nameSpan,
            ScopeFrame scope,
            int scopeStartOffset,
            bool isFunction,
            bool isMeasure)
        {
            DaxSymbol? duplicate = null;
            DaxSymbol? shadowed = null;

            if (isFunction)
            {
                scope.FunctionBindings.TryGetValue(name, out duplicate);
                shadowed = duplicate is null ? scope.Parent?.LookupFunction(name) : null;
            }
            else if (isMeasure)
            {
                scope.MeasureBindings.TryGetValue(name, out duplicate);
                shadowed = duplicate is null ? scope.Parent?.LookupMeasure(name) : null;
            }
            else if (kind is DaxSymbolKind.LocalVariable or DaxSymbolKind.QueryVariable or DaxSymbolKind.UdfParameter)
            {
                scope.ValueBindings.TryGetValue(name, out duplicate);
                shadowed = duplicate is null ? scope.Parent?.LookupValue(name) : null;
            }

            var sym = new DaxSymbol(name, kind, declaringNode, nameSpan, scope.Owner, scopeStartOffset, shadowed, duplicate);
            _symbols.Add(sym);
            _symbolsByDeclStart[nameSpan.Start] = sym;

            if (isFunction)
                scope.FunctionBindings[name] = sym;
            else if (isMeasure)
                scope.MeasureBindings[name] = sym;
            else if (kind is DaxSymbolKind.LocalVariable or DaxSymbolKind.QueryVariable or DaxSymbolKind.UdfParameter)
                scope.ValueBindings[name] = sym;

            return sym;
        }

        private void RecordReference(DaxSymbol symbol, SyntaxNode node, TextSpan span)
        {
            var reference = new DaxSymbolReference(symbol, node, span);
            symbol.AddReference(reference);
            _references.Add(reference);
            _refsBySpanStart[span.Start] = reference;
            _edges.Add(new DaxDependencyEdge(_currentOwnerName, symbol.Name, "LocalSymbol", span));
        }

        private static string FormatName(NameSyntax name) => name switch
        {
            QualifiedNameSyntax q => $"{DaxSyntaxFacts.QuoteTableName(q.QualifierName)}{DaxSyntaxFacts.QuoteBracketedName(q.ObjectName)}",
            _ => GetNameValueText(name)
        };

        internal static string GetNameValueText(NameSyntax name) => name switch
        {
            IdentifierNameSyntax id => id.ValueText,
            QuotedNameSyntax q => q.ValueText,
            BracketedNameSyntax b => b.ValueText,
            DottedNameSyntax d => d.ValueText,
            QualifiedNameSyntax qual => $"{qual.QualifierName}[{qual.ObjectName}]",
            _ => name.ToString().Trim()
        };

        internal DaxScopeAnalysis Build()
        {
            var graph = new DaxDependencyGraph(
                _edges,
                _externalTables.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray(),
                _externalQualified.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray(),
                _externalUnqualified.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray(),
                _externalFunctions.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray());

            return new DaxScopeAnalysis(tree, _symbols, _references, graph, _symbolsByDeclStart, _refsBySpanStart);
        }
    }
}
