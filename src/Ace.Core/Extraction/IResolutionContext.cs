using Ace.Core.Parsing;

namespace Ace.Core.Extraction;

/// <summary>
/// Stage 3.5 of the extraction pipeline (ADR-008 D1): the repository-wide, scope-aware symbol registry
/// that replaces the two arbitrary-winner heurisms in the builder
/// (<c>GraphBuilder.cs:508</c> <c>pool[0]</c>, <c>:524</c> <c>ids[0]</c>).
/// </summary>
/// <remarks>
/// <b>DC2-C4 (binding):</b> an unresolved reference is a diagnostic, never a guessed edge. A resolver
/// that cannot pick a unique target reports ambiguity (<see cref="IsAmbiguous"/> /
/// <see cref="Candidates"/>) so the caller can emit an <c>UnresolvedSymbol</c> diagnostic instead of
/// inventing a winner (AC-60a, AC-59b). The production implementation is
/// <c>Parsing/RepositorySymbolTable.cs</c> (ADR-008 Tier 1).
/// </remarks>
public interface IResolutionContext
{
    /// <summary>Adds one file's extracted symbols to the repository-wide table.</summary>
    /// <param name="analysis">Analyzer output for a single file.</param>
    void Add(FileAnalysis analysis);

    /// <summary>Resolves a type name written in source form to a repository type key.</summary>
    /// <param name="simpleOrQualifiedName">Simple or namespace-qualified type name.</param>
    /// <param name="fromNamespace">Namespace of the referring declaration (may be empty).</param>
    /// <param name="usings">Using directives of the referring file, in source order.</param>
    ResolveResult ResolveType(string simpleOrQualifiedName, string fromNamespace, IReadOnlyList<string> usings);

    /// <summary>Resolves a method call on a known type key by name and arity (ADR-008 D1).</summary>
    /// <param name="typeKey">Resolved type key (the node id or qualified name the table was built with).</param>
    /// <param name="methodName">Called member name.</param>
    /// <param name="arity">Declared parameter count, or -1 when unknown at syntax level.</param>
    ResolveResult ResolveMethod(string typeKey, string methodName, int arity);

    /// <summary>True when <paramref name="key"/> has more than one equally plausible candidate (AC-60a).</summary>
    /// <param name="key">Symbol key as stored in the table.</param>
    bool IsAmbiguous(string key);

    /// <summary>All candidate ids for <paramref name="key"/>, in deterministic order; feeds the unresolved diagnostic.</summary>
    /// <param name="key">Symbol key as stored in the table.</param>
    IReadOnlyList<string> Candidates(string key);
}

/// <summary>
/// Outcome of a scoped resolution attempt. Never carries a "best guess": when the result is not a
/// single unambiguous hit, <see cref="Id"/> is null and the caller emits a diagnostic (DC2-C4).
/// </summary>
/// <param name="Id">Resolved key/id, or null when unresolved or ambiguous.</param>
/// <param name="Ambiguous">True when more than one candidate matched.</param>
/// <param name="CandidateIds">Deterministic candidate list (empty when nothing matched).</param>
/// <param name="Reason">Machine-readable outcome label, e.g. "resolved", "not-found", "ambiguous".</param>
public sealed record ResolveResult(string? Id, bool Ambiguous, IReadOnlyList<string> CandidateIds, string Reason)
{
    /// <summary>True when exactly one candidate matched.</summary>
    public bool IsResolved => Id is not null && !Ambiguous;

    /// <summary>An unresolved, empty result with the given reason.</summary>
    /// <param name="reason">Machine-readable outcome label.</param>
    public static ResolveResult Unresolved(string reason) => new(null, false, [], reason);
}
