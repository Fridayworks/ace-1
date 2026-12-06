using Ace.Core.Graph;

namespace Ace.Core.Extraction;

/// <summary>
/// Stage 6 of the extraction pipeline (REQ-DC002-10, ADR-009 D1). Behaviourally unchanged: it is the
/// interface form of <c>RelationshipGraph.Create(ICodeGraph, GraphBuildRequest)</c>
/// (<c>Graph/RelationshipGraph.cs:119</c>) — referential-integrity gate, <c>rel_</c> dedup, deterministic
/// ordering and <c>GraphId</c> computation (design §1.3 stage 6, "UNCHANGED").
/// </summary>
/// <remarks>
/// DC-002 only passes richer metadata through the request (§3.4). The id formulas are frozen
/// (DC2-C6, design §2.6) and <see cref="AnalysisCompleteness"/> must never enter them (AC-75d, ADR-016 D4).
/// </remarks>
public interface IGraphNormalizer
{
    /// <summary>Normalises a raw graph into an immutable, identity-stamped snapshot.</summary>
    /// <param name="graph">Stage-5 output.</param>
    /// <param name="request">Build parameters (root, revision, analyzer version, built-at, optional completeness/diagnostics).</param>
    RelationshipGraph Normalize(ICodeGraph graph, GraphBuildRequest request);
}
