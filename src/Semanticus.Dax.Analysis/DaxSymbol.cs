using Semanticus.Dax.Syntax;
using Semanticus.Dax.Text;

namespace Semanticus.Dax.Analysis;

/// <summary>Kind of locally declared DAX symbol tracked by <see cref="DaxScopeAnalyzer"/>.</summary>
public enum DaxSymbolKind
{
    /// <summary>A local <c>VAR name = expr</c> inside a <c>VAR ... RETURN</c> expression.</summary>
    LocalVariable = 0,

    /// <summary>A query-level <c>VAR name = expr</c> inside a <c>DEFINE</c> section.</summary>
    QueryVariable = 1,

    /// <summary>A parameter declared on a DAX user-defined function lambda.</summary>
    UdfParameter = 2,

    /// <summary>A query-level <c>MEASURE</c> inside a <c>DEFINE</c> section.</summary>
    QueryMeasure = 3,

    /// <summary>A query-level <c>COLUMN</c> inside a <c>DEFINE</c> section.</summary>
    QueryColumn = 4,

    /// <summary>A query-level <c>TABLE</c> inside a <c>DEFINE</c> section.</summary>
    QueryTable = 5,

    /// <summary>A query-level <c>FUNCTION</c> inside a <c>DEFINE</c> section.</summary>
    QueryFunction = 6,

    /// <summary>A query-level <c>MPARAMETER</c> inside a <c>DEFINE</c> section.</summary>
    QueryMParameter = 7,

    /// <summary>A query-level <c>ENTITY</c> inside a <c>DEFINE</c> section.</summary>
    QueryEntity = 8
}

/// <summary>A locally declared DAX symbol (variable, UDF parameter, or query <c>DEFINE</c> declaration).</summary>
public sealed class DaxSymbol
{
    private readonly List<DaxSymbolReference> _references = new();

    internal DaxSymbol(
        string name,
        DaxSymbolKind kind,
        SyntaxNode declaringNode,
        TextSpan nameSpan,
        SyntaxNode scopeOwner,
        int scopeStartOffset,
        DaxSymbol? shadowedSymbol,
        DaxSymbol? duplicateOf)
    {
        Name = name;
        Kind = kind;
        DeclaringNode = declaringNode;
        NameSpan = nameSpan;
        ScopeOwner = scopeOwner;
        ScopeStartOffset = scopeStartOffset;
        ShadowedSymbol = shadowedSymbol;
        DuplicateOf = duplicateOf;
    }

    /// <summary>Declared name (decoded for delimited <c>DEFINE</c> names, bare text for variables/parameters).</summary>
    public string Name { get; }

    /// <summary>The syntactic kind of declaration.</summary>
    public DaxSymbolKind Kind { get; }

    /// <summary>The syntax node that declares this symbol.</summary>
    public SyntaxNode DeclaringNode { get; }

    /// <summary>The exact source span of the declared symbol's identifier or target name.</summary>
    public TextSpan NameSpan { get; }

    /// <summary>The syntax node owning the lexical scope of this symbol.</summary>
    public SyntaxNode ScopeOwner { get; }

    /// <summary>Offset at which this symbol becomes visible inside <see cref="ScopeOwner"/>.</summary>
    public int ScopeStartOffset { get; }

    /// <summary>The outer symbol shadowed by this declaration, if any.</summary>
    public DaxSymbol? ShadowedSymbol { get; }

    /// <summary>An earlier declaration with the same name in the exact same scope, if any.</summary>
    public DaxSymbol? DuplicateOf { get; }

    /// <summary>All identifier or call references resolved to this symbol.</summary>
    public IReadOnlyList<DaxSymbolReference> References => _references;

    /// <summary><c>true</c> if this symbol has at least one resolved reference.</summary>
    public bool IsReferenced => _references.Count > 0;

    internal void AddReference(DaxSymbolReference reference) => _references.Add(reference);
}

/// <summary>A syntax reference bound to a locally declared <see cref="DaxSymbol"/>.</summary>
public sealed class DaxSymbolReference
{
    internal DaxSymbolReference(DaxSymbol symbol, SyntaxNode node, TextSpan span)
    {
        Symbol = symbol;
        Node = node;
        Span = span;
    }

    /// <summary>The resolved target symbol.</summary>
    public DaxSymbol Symbol { get; }

    /// <summary>The syntax node referencing <see cref="Symbol"/>.</summary>
    public SyntaxNode Node { get; }

    /// <summary>The exact source span of the reference.</summary>
    public TextSpan Span { get; }
}

/// <summary>A directed dependency edge from a local declaration to another local symbol or external reference.</summary>
public sealed class DaxDependencyEdge
{
    internal DaxDependencyEdge(string fromName, string toName, string toKind, TextSpan referenceSpan)
    {
        FromName = fromName;
        ToName = toName;
        ToKind = toKind;
        ReferenceSpan = referenceSpan;
    }

    /// <summary>Name of the declaring symbol (or <c>"&lt;root&gt;"</c> for top-level expressions/evaluate statements).</summary>
    public string FromName { get; }

    /// <summary>Name of the referenced target (local variable, <c>'Table'[Column]</c>, <c>[Measure]</c>, or function name).</summary>
    public string ToName { get; }

    /// <summary>Category of target: <c>LocalSymbol</c>, <c>QualifiedReference</c>, <c>UnqualifiedReference</c>, or <c>FunctionCall</c>.</summary>
    public string ToKind { get; }

    /// <summary>Source span of the reference expression.</summary>
    public TextSpan ReferenceSpan { get; }
}

/// <summary>Local dependency graph extracted from a DAX expression, UDF, or query without requiring a semantic model.</summary>
public sealed class DaxDependencyGraph
{
    internal DaxDependencyGraph(
        IReadOnlyList<DaxDependencyEdge> edges,
        IReadOnlyList<string> externalTables,
        IReadOnlyList<string> externalQualifiedReferences,
        IReadOnlyList<string> externalUnqualifiedReferences,
        IReadOnlyList<string> externalFunctions)
    {
        Edges = edges;
        ExternalTables = externalTables;
        ExternalQualifiedReferences = externalQualifiedReferences;
        ExternalUnqualifiedReferences = externalUnqualifiedReferences;
        ExternalFunctions = externalFunctions;
    }

    /// <summary>All directed dependency edges in source order.</summary>
    public IReadOnlyList<DaxDependencyEdge> Edges { get; }

    /// <summary>Distinct external table names referenced via qualified references (case-insensitive).</summary>
    public IReadOnlyList<string> ExternalTables { get; }

    /// <summary>Distinct external qualified references formatted as <c>'Table'[Object]</c>.</summary>
    public IReadOnlyList<string> ExternalQualifiedReferences { get; }

    /// <summary>Distinct external unqualified bracketed references (excluding local query measures).</summary>
    public IReadOnlyList<string> ExternalUnqualifiedReferences { get; }

    /// <summary>Distinct external function names called (excluding local <c>DEFINE FUNCTION</c> definitions).</summary>
    public IReadOnlyList<string> ExternalFunctions { get; }
}
