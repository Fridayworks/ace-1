namespace Ace.Core.Extraction;

/// <summary>
/// Quantified analysis completeness (ADR-012 D3, design §2.3). Carried on <c>GraphMetadata</c> and
/// reported through status; it is <b>never</b> an input to <c>GraphId</c> or <c>rel_</c> (AC-75d,
/// ADR-016 D4) so an environment-dependent diagnostic cannot masquerade as a content change (RR-7).
/// </summary>
/// <remarks>
/// <see cref="IsComplete"/> is derived by <see cref="Derive"/>, never hand-set (ADR-012 D3).
/// It is deliberately not gated on <see cref="IncompleteSemanticAnalysis"/>: an external base type is a
/// normal fact about every real repository, so gating on it would make the flag permanently false
/// (design §4.4).
/// </remarks>
/// <param name="IsComplete">True only when every blocking count is zero.</param>
/// <param name="FilesDiscovered">Files the scanner reported for the analyzed languages.</param>
/// <param name="FilesAnalyzed">Files that produced a symbol result (the denominator, ADR-012 D3).</param>
/// <param name="FilesSkipped">Files not analyzed (read failure, size cap, unsupported language).</param>
/// <param name="UnsupportedSyntax">Exact <see cref="ExtractionDiagnosticCategory.UnsupportedSyntax"/> count.</param>
/// <param name="UnresolvedSymbols">Exact <see cref="ExtractionDiagnosticCategory.UnresolvedSymbol"/> count.</param>
/// <param name="MissingProjectReferences">Exact <see cref="ExtractionDiagnosticCategory.MissingProjectReference"/> count.</param>
/// <param name="CompilationErrors">Exact <see cref="ExtractionDiagnosticCategory.CompilationError"/> count (Tier 2 only).</param>
/// <param name="IncompleteSemanticAnalysis">Exact <see cref="ExtractionDiagnosticCategory.IncompleteSemanticAnalysis"/> count.</param>
/// <param name="ExtractionFailures">Exact <see cref="ExtractionDiagnosticCategory.ExtractionFailure"/> count.</param>
/// <param name="SemanticDepth">Which tier produced this graph: "SyntaxOnly" | "InRepo" | "Compilation".</param>
/// <param name="DiagnosticsTruncated">True when persisted samples hit the per-category cap (AC-74d).</param>
public sealed record AnalysisCompleteness(
    bool IsComplete,
    int FilesDiscovered,
    int FilesAnalyzed,
    int FilesSkipped,
    int UnsupportedSyntax,
    int UnresolvedSymbols,
    int MissingProjectReferences,
    int CompilationErrors,
    int IncompleteSemanticAnalysis,
    int ExtractionFailures,
    string SemanticDepth,
    bool DiagnosticsTruncated)
{
    /// <summary>
    /// Derives the record from raw counts, computing <see cref="IsComplete"/> per ADR-012 D3 / design §4.4.
    /// The orchestrator calls this; no caller sets the flag directly.
    /// </summary>
    /// <param name="filesDiscovered">Files reported by discovery.</param>
    /// <param name="filesAnalyzed">Files that produced a symbol result.</param>
    /// <param name="filesSkipped">Files not analyzed.</param>
    /// <param name="diagnostics">All diagnostics of the run; counts are derived from them.</param>
    /// <param name="semanticDepth">Tier label (ADR-008 D2).</param>
    /// <param name="diagnosticsTruncated">Whether the persisted sample list was capped.</param>
    public static AnalysisCompleteness Derive(
        int filesDiscovered,
        int filesAnalyzed,
        int filesSkipped,
        IReadOnlyList<ExtractionDiagnostic> diagnostics,
        string semanticDepth,
        bool diagnosticsTruncated)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);

        var unsupported = Count(diagnostics, ExtractionDiagnosticCategory.UnsupportedSyntax);
        var unresolved = Count(diagnostics, ExtractionDiagnosticCategory.UnresolvedSymbol);
        var missing = Count(diagnostics, ExtractionDiagnosticCategory.MissingProjectReference);
        var compilation = Count(diagnostics, ExtractionDiagnosticCategory.CompilationError);
        var incomplete = Count(diagnostics, ExtractionDiagnosticCategory.IncompleteSemanticAnalysis);
        var failure = Count(diagnostics, ExtractionDiagnosticCategory.ExtractionFailure);

        return new AnalysisCompleteness(
            IsComplete: filesSkipped == 0 && unsupported == 0 && unresolved == 0 &&
                        missing == 0 && compilation == 0 && failure == 0,
            FilesDiscovered: filesDiscovered,
            FilesAnalyzed: filesAnalyzed,
            FilesSkipped: filesSkipped,
            UnsupportedSyntax: unsupported,
            UnresolvedSymbols: unresolved,
            MissingProjectReferences: missing,
            CompilationErrors: compilation,
            IncompleteSemanticAnalysis: incomplete,
            ExtractionFailures: failure,
            SemanticDepth: semanticDepth,
            DiagnosticsTruncated: diagnosticsTruncated);
    }

    /// <summary>Exact number of sites reported for one category (samples are capped, counts are not).</summary>
    /// <param name="diagnostics">Diagnostics of the run.</param>
    /// <param name="category">Category to count.</param>
    public static int Count(IReadOnlyList<ExtractionDiagnostic> diagnostics, ExtractionDiagnosticCategory category)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var total = 0;
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Category == category)
            {
                total += Math.Max(1, diagnostic.Occurrences);
            }
        }

        return total;
    }
}
