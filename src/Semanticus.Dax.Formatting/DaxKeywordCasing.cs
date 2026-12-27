namespace Semanticus.Dax.Formatting;

/// <summary>Controls how DAX keyword tokens (such as <c>VAR</c>, <c>RETURN</c>, <c>DEFINE</c>, <c>EVALUATE</c>) are cased during formatting.</summary>
public enum DaxKeywordCasing
{
    /// <summary>Normalize DAX keywords to uppercase (e.g. <c>VAR</c>, <c>RETURN</c>, <c>EVALUATE</c>).</summary>
    Uppercase = 0,

    /// <summary>Preserve each keyword token's original casing from the source text.</summary>
    Preserve = 1,

    /// <summary>Normalize DAX keywords to lowercase (e.g. <c>var</c>, <c>return</c>, <c>evaluate</c>).</summary>
    Lowercase = 2
}
