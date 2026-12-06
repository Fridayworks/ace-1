namespace Ace.Core.Extraction;

/// <summary>
/// Per-stage observability record (REQ-DC002-13, ADR-009 D7). Every pipeline stage returns one, so a
/// slow or lossy stage is visible in the run result instead of being inferred from the artefact.
/// </summary>
/// <param name="StageName">Stage label, e.g. "symbols".</param>
/// <param name="ItemsProduced">Items this stage emitted (files, projects, candidates, nodes …).</param>
/// <param name="ItemsSkipped">Items this stage deliberately did not process (ADR-014 caps, unreadable files).</param>
/// <param name="DiagnosticCount">Diagnostics attributed to this stage (exact count, not sample length).</param>
/// <param name="DurationMs">Wall-clock duration in milliseconds; recorded, never asserted as a threshold (ADR-014 D6).</param>
public sealed record ExtractionStageResult(
    string StageName,
    int ItemsProduced,
    int ItemsSkipped,
    int DiagnosticCount,
    long DurationMs);
