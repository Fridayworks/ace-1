using Ace.Core.Graph;
using Ace.Core.Indexing;

namespace Ace.Core.Extraction;

/// <summary>
/// Aggregate returned by <see cref="GraphExtractor"/> and consumed by status/diagnostics surfaces
/// (ADR-012 D7, design §2.3).
/// </summary>
/// <param name="Graph">The normalised snapshot produced by the run.</param>
/// <param name="Stages">Per-stage accounting, in execution order (REQ-DC002-13).</param>
/// <param name="Diagnostics">Capped samples with exact counts carried on <paramref name="Completeness"/> (ADR-012 D6).</param>
/// <param name="Completeness">Derived completeness of the run (ADR-012 D3).</param>
/// <param name="ChangeSummary">Incremental diff, surfaced but not acted on — the Phase-5 seam (ADR-017 D7).</param>
public sealed record ExtractionRunResult(
    RelationshipGraph Graph,
    IReadOnlyList<ExtractionStageResult> Stages,
    IReadOnlyList<ExtractionDiagnostic> Diagnostics,
    AnalysisCompleteness Completeness,
    IndexDiff? ChangeSummary);
