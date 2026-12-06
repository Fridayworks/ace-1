using Ace.Core.Graph;
using Ace.Core.Models;
using Ace.Core.Parsing;

namespace Ace.Core.Extraction;

/// <summary>
/// Stage 4 of the extraction pipeline (REQ-DC002-10, -11, -15, ADR-009 D1). Language-keyed, and
/// extracted verbatim from the five private builders in <c>GraphBuilder.cs:262-467</c>
/// (AddInheritanceEdges, AddReferenceEdges, AddCallEdges, AddProjectDependencyEdges, AddTestEdges).
/// </summary>
/// <remarks>
/// <b>Phase A boundary (task contract):</b> the interface is declared here; the relationship path inside
/// <c>GraphBuilder</c> keeps running as it does today and is moved into an implementation in Phase B.
/// Every former silent <c>continue</c> becomes a diagnostic in that move (ADR-012 D2, AC-59b).
/// </remarks>
public interface IRelationshipExtractor
{
    /// <summary>Language this extractor handles, e.g. "C#" — same vocabulary as <see cref="Parsing.IAnalyzer.Language"/>.</summary>
    string Language { get; }

    /// <summary>Produces relationship candidates (with evidence, without identity) for a repository slice.</summary>
    /// <param name="files">Stage-3 outputs (repository-relative path + analysis).</param>
    /// <param name="projects">Stage-2 project metadata (drives DEPENDS_ON).</param>
    /// <param name="resolution">Stage-3.5 scoped resolver (DC2-C4: no guessing).</param>
    /// <param name="ct">Cancellation token.</param>
    RelationshipExtractResult Extract(
        IReadOnlyList<AnalyzedFile> files,
        IReadOnlyList<CsprojInfo> projects,
        IResolutionContext resolution,
        CancellationToken ct = default);
}

/// <summary>
/// A relationship produced by stage 4 before normalisation. Carries evidence, not identity: the
/// <c>rel_</c> identifier is computed by stage 6 and is never an input here (ADR-003, ADR-011 D5).
/// </summary>
/// <param name="SourceId">Graph node id of the fact's source.</param>
/// <param name="TargetId">Graph node id of the fact's target.</param>
/// <param name="Type">Relationship kind (existing <see cref="EdgeType"/> vocabulary, unchanged).</param>
/// <param name="Confidence">Evidence strength (ADR-004 vocabulary).</param>
/// <param name="ConfidenceScore">0.0–1.0; heuristic edges must stay below 1.0.</param>
/// <param name="Evidence">Why the edge exists, e.g. "base-list", "invocation".</param>
/// <param name="Site">Structured source region, when known (ADR-011 D1).</param>
/// <param name="UnresolvedReason">Non-null means NO edge is emitted (DC2-C4) and a diagnostic is recorded instead.</param>
public sealed record RelationshipCandidate(
    string SourceId,
    string TargetId,
    EdgeType Type,
    Confidence Confidence,
    double ConfidenceScore,
    string Evidence,
    SourceLocation? Site,
    string? UnresolvedReason);

/// <summary>
/// Stage-4 output: the emittable candidates, the rejected sites and their diagnostics.
/// Invariant AC-59b (<c>emitted edges + unresolved diagnostics ≥ candidate sites</c>) is asserted by the
/// orchestrator over this record, never assumed.
/// </summary>
/// <param name="Candidates">Relationships proposed for normalisation.</param>
/// <param name="Diagnostics">Unresolved / rejected sites, one per silent-drop predecessor.</param>
/// <param name="CandidateSiteCount">Total candidate sites examined, so AC-59b is checkable.</param>
public sealed record RelationshipExtractResult(
    IReadOnlyList<RelationshipCandidate> Candidates,
    IReadOnlyList<ExtractionDiagnostic> Diagnostics,
    int CandidateSiteCount);
