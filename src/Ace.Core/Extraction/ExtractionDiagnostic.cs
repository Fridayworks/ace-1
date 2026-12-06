namespace Ace.Core.Extraction;

/// <summary>
/// Diagnostic category (ADR-012 D2). Exactly the six categories REQ-DC002-73 requires — none invented,
/// none omitted. Each maps to a producer stage and a completeness rule in design §4.1.
/// </summary>
public enum ExtractionDiagnosticCategory
{
    /// <summary>Roslyn reported a parse error/warning: the file was malformed but partially analyzed.</summary>
    UnsupportedSyntax,

    /// <summary>A name could not be resolved to a unique repository symbol; no edge was guessed (DC2-C4).</summary>
    UnresolvedSymbol,

    /// <summary>A project or solution reference points at something that does not exist on disk.</summary>
    MissingProjectReference,

    /// <summary>A semantic compilation diagnostic — structurally empty under Tier 1 (ADR-012 D8).</summary>
    CompilationError,

    /// <summary>Resolution depth was below the ideal (external base types, missing reference packs).</summary>
    IncompleteSemanticAnalysis,

    /// <summary>An exception, I/O refusal, cancellation or cap breach contained by a stage (ADR-012 D1).</summary>
    ExtractionFailure,
}

/// <summary>
/// A single extraction finding (ADR-012 D1/D6). Persisted as a capped sample (default 200 per category,
/// selected by the stable sort <c>(Category, RelativePath, Line, Column, Symbol)</c>) alongside exact
/// counts on <see cref="AnalysisCompleteness"/>.
/// </summary>
/// <remarks>
/// DC2-C9 (binding): diagnostics never enter <c>RepositoryStatus.FailedFiles</c>; that field keeps its
/// DC-001 meaning ("could not be read or hashed").
/// </remarks>
/// <param name="Category">One of the six ADR-012 categories.</param>
/// <param name="Severity">"error", "warning" or "info".</param>
/// <param name="Stage">Producing stage label, e.g. "symbols".</param>
/// <param name="RelativePath">Repository-relative path, forward slashes; null when not file-scoped.</param>
/// <param name="Line">1-based line; 0 when unknown.</param>
/// <param name="Column">1-based column; 0 when unknown (ADR-011 D4).</param>
/// <param name="Message">Human-readable explanation.</param>
/// <param name="Symbol">Symbol the finding is about, when applicable.</param>
/// <param name="Occurrences">Exact repeat count this sample stands for (ADR-012 D6).</param>
public sealed record ExtractionDiagnostic(
    ExtractionDiagnosticCategory Category,
    string Severity,
    string Stage,
    string? RelativePath,
    int Line,
    int Column,
    string Message,
    string? Symbol,
    int Occurrences);
